Option Strict On

Imports System.IO
Imports OracleServerDashboard.Tests.Core
Imports Xunit

Public Class ParserTests

    Friend Const Sample As String =
"##STAT
cpu  1000 0 500 8000 500 0 0 0 0 0
cpu0 500 0 250 4000 250 0 0 0 0 0
cpu1 500 0 250 4000 250 0 0 0 0 0
##MEM
MemTotal:       24000000 kB
MemAvailable:    6000000 kB
SwapTotal:             0 kB
SwapFree:              0 kB
##UP
93784.55 180000.00
##LOAD
0.52 0.40 0.31 1/234 5678
##DF
Filesystem      1-blocks       Used  Available Capacity Mounted on
/dev/sda1    50000000000 45000000000 5000000000      90% /
/dev/sda1    50000000000 45000000000 5000000000      90% /var/snap/x
/dev/sda15     104857600    6291456   98566144       7% /boot/efi
/dev/sdb1    10000000000 1000000000 9000000000      10% /mnt/my data
##NET
Inter-|   Receive                                                |  Transmit
 face |bytes    packets errs drop fifo frame compressed multicast|bytes    packets errs drop fifo colls carrier compressed
    lo: 999999 10 0 0 0 0 0 0 999999 10 0 0 0 0 0 0
  ens3: 1000 10 0 0 0 0 0 0 2000 20 0 0 0 0 0 0
docker0:500 5 0 0 0 0 0 0 100 1 0 0 0 0 0 0
##HOST
oracle-box
6.8.0-1015-oracle
##OS
Ubuntu 24.04.1 LTS
##FAILED
nginx.service loaded failed failed A high performance web server
##END
"

    <Fact>
    Public Sub Parses_all_sections()
        Dim s = MetricsParser.Parse(Sample)
        Assert.Equal(10000L, s.CpuTotal)
        Assert.Equal(8500L, s.CpuIdle)
        Assert.Equal(2, s.CpuCores)
        Assert.Equal(75.0, s.RamPercent, 3)
        Assert.Equal(0.0, s.SwapPercent)
        Assert.Equal(93784.55, s.UptimeSeconds, 2)
        Assert.Equal(0.52, s.Load1, 3)
        Assert.Equal(0.31, s.Load15, 3)
        Assert.Equal("oracle-box", s.Hostname)
        Assert.Equal("6.8.0-1015-oracle", s.Kernel)
        Assert.Equal("Ubuntu 24.04.1 LTS", s.OsName)
        Assert.Equal({"nginx.service"}, s.FailedUnits)
    End Sub

    <Fact>
    Public Sub Network_skips_loopback_and_handles_no_space_after_colon()
        Dim s = MetricsParser.Parse(Sample)
        Assert.Equal(1500L, s.NetRxBytes)
        Assert.Equal(2100L, s.NetTxBytes)
    End Sub

    <Fact>
    Public Sub Disks_dedupe_same_device_and_keep_spaces_in_mount()
        Dim s = MetricsParser.Parse(Sample)
        Assert.Equal(3, s.Disks.Count)
        Assert.Contains(s.Disks, Function(d) d.Mount = "/")
        Assert.Contains(s.Disks, Function(d) d.Mount = "/mnt/my data")
        Assert.DoesNotContain(s.Disks, Function(d) d.Mount = "/var/snap/x")
        Assert.Equal(90.0, s.MaxDiskPercent, 3)
    End Sub

    <Fact>
    Public Sub Incomplete_output_throws()
        Assert.Throws(Of FormatException)(Function() MetricsParser.Parse("##STAT" & vbLf & "cpu 1 2 3"))
    End Sub

    <Fact>
    Public Sub Windows_line_endings_work()
        Dim s = MetricsParser.Parse(Sample.Replace(vbLf, vbCrLf))
        Assert.Equal("oracle-box", s.Hostname)
    End Sub

    <Fact>
    Public Sub Rates_from_two_snapshots()
        Dim a As New Snapshot With {.TakenAt = New DateTime(2026, 1, 1, 0, 0, 0), .CpuTotal = 1000, .CpuIdle = 900, .NetRxBytes = 0, .NetTxBytes = 0}
        Dim b As New Snapshot With {.TakenAt = a.TakenAt.AddSeconds(2), .CpuTotal = 2000, .CpuIdle = 1400, .NetRxBytes = 2000, .NetTxBytes = 1000}
        Dim r = MetricsParser.ComputeRates(a, b)
        Assert.Equal(50.0, r.CpuPercent, 3)
        Assert.Equal(1000.0, r.RxBytesPerSec, 3)
        Assert.Equal(500.0, r.TxBytesPerSec, 3)
    End Sub

    <Fact>
    Public Sub Rates_never_negative_after_reboot()
        Dim a As New Snapshot With {.TakenAt = New DateTime(2026, 1, 1), .CpuTotal = 5000, .CpuIdle = 4000, .NetRxBytes = 99999}
        Dim b As New Snapshot With {.TakenAt = a.TakenAt.AddSeconds(5), .CpuTotal = 100, .CpuIdle = 90, .NetRxBytes = 10}
        Dim r = MetricsParser.ComputeRates(a, b)
        Assert.Equal(0.0, r.CpuPercent)
        Assert.Equal(0.0, r.RxBytesPerSec)
    End Sub

End Class

Public Class ServiceTests

    <Fact>
    Public Sub Parses_units_with_and_without_bullet()
        Dim text = "ssh.service loaded active running OpenBSD Secure Shell server" & vbLf &
                   "● nginx.service loaded failed failed A high performance web server" & vbLf &
                   "sys-kernel.mount loaded active mounted Kernel" & vbLf
        Dim list = Services.ParseUnits(text)
        Assert.Equal(2, list.Count)
        Assert.Equal("nginx.service", list(0).Unit)
        Assert.Equal("failed", list(0).Active)
        Assert.Equal("OpenBSD Secure Shell server", list(1).Description)
    End Sub

    <Theory>
    <InlineData("nginx.service", True)>
    <InlineData("getty@tty1.service", True)>
    <InlineData("systemd-fsck@dev-disk-by\x2duuid-1234.service", True)>
    <InlineData("nginx", False)>
    <InlineData("a.service; rm -rf /", False)>
    <InlineData("x'.service", False)>
    <InlineData("$(reboot).service", False)>
    <InlineData("", False)>
    Public Sub Validates_unit_names(name As String, ok As Boolean)
        Assert.Equal(ok, Services.IsValidUnitName(name))
    End Sub

    <Fact>
    Public Sub Action_command_is_quoted_and_non_interactive()
        Assert.Equal("sudo -n systemctl restart -- 'nginx.service' 2>&1", Services.ActionCommand(ServiceAction.Restart, "nginx.service"))
        Assert.Throws(Of ArgumentException)(Function() Services.ActionCommand(ServiceAction.Stop, "a;b.service"))
    End Sub

    <Fact>
    Public Sub Logs_command_clamps_line_count()
        Assert.Contains("-n 2000", Services.LogsCommand("ssh.service", 999999))
        Assert.Contains("-n 10 ", Services.LogsCommand("ssh.service", 1))
    End Sub

    <Fact>
    Public Sub Quote_escapes_single_quotes()
        Assert.Equal("'it'\''s'", Services.Quote("it's"))
    End Sub

End Class

Public Class AlertTests

    Private Shared Function Profile() As ServerProfile
        Return New ServerProfile With {.Name = "Oracle", .CpuAlertPercent = 90, .RamAlertPercent = 90, .DiskAlertPercent = 90}
    End Function

    Private Shared Function Snap(Optional ramPct As Integer = 50, Optional diskPct As Integer = 50, Optional failed As String() = Nothing) As Snapshot
        Dim s As New Snapshot With {.MemTotalKb = 100, .MemAvailableKb = 100 - ramPct}
        s.Disks.Add(New DiskInfo With {.Mount = "/", .UsedBytes = diskPct, .AvailBytes = 100 - diskPct, .SizeBytes = 100})
        If failed IsNot Nothing Then s.FailedUnits.AddRange(failed)
        Return s
    End Function

    <Fact>
    Public Sub Offline_needs_two_failures_and_fires_once()
        Dim a As New AlertEvaluator, p = Profile()
        Assert.Empty(a.PollFailed(p, "timeout"))
        Dim ev = a.PollFailed(p, "timeout")
        Assert.Single(ev)
        Assert.True(ev(0).IsProblem)
        Assert.Empty(a.PollFailed(p, "timeout"))
        Dim back = a.PollSucceeded(p, Snap(), Nothing)
        Assert.Single(back)
        Assert.False(back(0).IsProblem)
    End Sub

    <Fact>
    Public Sub Cpu_spike_is_ignored_but_sustained_load_alerts()
        Dim a As New AlertEvaluator, p = Profile()
        Dim high As New Rates With {.CpuPercent = 99}
        Assert.Empty(a.PollSucceeded(p, Snap(), high))
        Assert.Empty(a.PollSucceeded(p, Snap(), New Rates With {.CpuPercent = 10}))
        Assert.Empty(a.PollSucceeded(p, Snap(), high))
        Assert.Empty(a.PollSucceeded(p, Snap(), high))
        Dim ev = a.PollSucceeded(p, Snap(), high)
        Assert.Single(ev)
        Assert.Equal("cpu", ev(0).Key)
        ' 87% is below the limit but inside the hysteresis band: no "ok" yet
        Assert.Empty(a.PollSucceeded(p, Snap(), New Rates With {.CpuPercent = 87}))
        Dim ok = a.PollSucceeded(p, Snap(), New Rates With {.CpuPercent = 20})
        Assert.Single(ok)
        Assert.False(ok(0).IsProblem)
    End Sub

    <Fact>
    Public Sub Disk_alert_per_mount()
        Dim a As New AlertEvaluator, p = Profile()
        Dim ev = a.PollSucceeded(p, Snap(diskPct:=95), Nothing)
        Assert.Single(ev)
        Assert.Equal("disk:/", ev(0).Key)
        Assert.Empty(a.PollSucceeded(p, Snap(diskPct:=95), Nothing))
        Assert.Single(a.PollSucceeded(p, Snap(diskPct:=40), Nothing))
    End Sub

    <Fact>
    Public Sub Failed_service_alerts_and_clears()
        Dim a As New AlertEvaluator, p = Profile()
        Dim ev = a.PollSucceeded(p, Snap(failed:={"nginx.service"}), Nothing)
        Assert.Single(ev)
        Assert.Contains("nginx.service", ev(0).Message)
        Assert.Empty(a.PollSucceeded(p, Snap(failed:={"nginx.service"}), Nothing))
        Dim cleared = a.PollSucceeded(p, Snap(), Nothing)
        Assert.Single(cleared)
        Assert.False(cleared(0).IsProblem)
    End Sub

    <Fact>
    Public Sub Ram_needs_two_polls()
        Dim a As New AlertEvaluator, p = Profile()
        Assert.Empty(a.PollSucceeded(p, Snap(ramPct:=95), Nothing))
        Assert.Single(a.PollSucceeded(p, Snap(ramPct:=95), Nothing))
    End Sub

End Class

Public Class FormatAndStoreTests

    <Fact>
    Public Sub Formats_uptime_and_speed()
        Assert.Equal("1 ημ. 2 ώρ.", Fmt.Uptime(93784))
        Assert.Equal("5 λεπ.", Fmt.Uptime(300))
        Assert.EndsWith("Mbps", Fmt.Speed(37500000))
        Assert.Equal("0 B", Fmt.Bytes(0))
    End Sub

    <Fact>
    Public Sub Profiles_round_trip_and_broken_file_is_kept()
        Dim dir = Path.Combine(Path.GetTempPath(), "sd-test-" & Guid.NewGuid().ToString("N"))
        Try
            Dim store As New ProfileStore(Path.Combine(dir, "profiles.json"))
            Assert.Empty(store.Load())
            store.Save({New ServerProfile With {.Name = "Oracle", .Host = "1.2.3.4", .HostKeySha256 = "abc"}})
            Dim loaded = store.Load()
            Assert.Single(loaded)
            Assert.Equal("1.2.3.4", loaded(0).Host)
            Assert.Equal("abc", loaded(0).HostKeySha256)

            File.WriteAllText(store.FilePath, "{ not json")
            Assert.Empty(store.Load())
            Assert.True(File.Exists(store.FilePath & ".broken"))
        Finally
            If Directory.Exists(dir) Then Directory.Delete(dir, True)
        End Try
    End Sub

End Class

Public Class RealLinuxTests

    ''' <summary>Runs the real poll command on this machine when it is Linux (CI on Windows skips it).</summary>
    <Fact>
    Public Sub Poll_script_parses_on_real_linux()
        If Not OperatingSystem.IsLinux() Then Return
        Dim psi As New Diagnostics.ProcessStartInfo("/bin/sh", {"-c", MetricsParser.PollScript}) With {
            .RedirectStandardOutput = True, .UseShellExecute = False}
        Dim output As String
        Using p = Diagnostics.Process.Start(psi)
            output = p.StandardOutput.ReadToEnd()
            p.WaitForExit()
        End Using
        Dim s = MetricsParser.Parse(output)
        Assert.True(s.CpuTotal > 0)
        Assert.True(s.CpuCores >= 1)
        Assert.True(s.MemTotalKb > 0)
        Assert.True(s.UptimeSeconds > 0)
        Assert.NotEmpty(s.Hostname)
        Assert.NotEmpty(s.Disks)
    End Sub

End Class

Public Class DesktopTests

    <Fact>
    Public Sub No_desktop_like_the_users_oracle_vm()
        Dim d = Desktop.Parse("##SESSIONS" & vbLf & "##XRDP" & vbLf & "##ACTIVE" & vbLf & "inactive" & vbLf & "##LISTEN" & vbLf & "##END" & vbLf)
        Assert.False(d.HasDesktop)
        Assert.False(d.Ready)
        Assert.Equal("Desktop: δεν υπάρχει", d.Summary())
    End Sub

    <Fact>
    Public Sub Xfce_with_local_xrdp_is_ready()
        Dim d = Desktop.Parse("##SESSIONS" & vbLf & "xfce.desktop" & vbLf & "##XRDP" & vbLf & "install ok installed" & vbLf &
                              "##ACTIVE" & vbLf & "active" & vbLf & "##LISTEN" & vbLf & "127.0.0.1:3389" & vbLf & "##END" & vbLf)
        Assert.True(d.Ready)
        Assert.False(d.ExposedToNetwork)
        Assert.Equal("XFCE", d.DesktopName)
        Assert.Contains("μόνο τοπικά", d.Summary())
    End Sub

    <Theory>
    <InlineData("0.0.0.0:3389", True)>
    <InlineData("*:3389", True)>
    <InlineData("[::]:3389", True)>
    <InlineData("10.0.0.5:3389", True)>
    <InlineData("127.0.0.1:3389", False)>
    <InlineData("[::1]:3389", False)>
    Public Sub Detects_xrdp_open_to_network(addr As String, exposed As Boolean)
        Dim d As New DesktopInfo
        d.ListenAddresses.Add(addr)
        Assert.Equal(exposed, d.ExposedToNetwork)
    End Sub

    <Fact>
    Public Sub Gnome_and_ubuntu_sessions_show_once()
        Dim d As New DesktopInfo
        d.Sessions.AddRange({"ubuntu", "ubuntu-xorg", "gnome"})
        Assert.Equal("GNOME", d.DesktopName)
    End Sub

    <Fact>
    Public Sub Install_script_keeps_xrdp_local_and_quotes_password()
        Dim s = Desktop.InstallScript("ubuntu", "pa'ss word")
        Assert.Contains("port=tcp://127.0.0.1:3389", s)
        Assert.Contains("0,/^port=/", s)
        Assert.Contains("'ubuntu:pa'\''ss word' | sudo -n chpasswd", s)
        Assert.DoesNotContain("chpasswd", Desktop.InstallScript("ubuntu", Nothing))
    End Sub

    <Fact>
    Public Sub Password_rules()
        Assert.NotNull(Desktop.CheckPassword("short", "short"))
        Assert.NotNull(Desktop.CheckPassword("longenough", "different1"))
        Assert.NotNull(Desktop.CheckPassword("line" & vbLf & "break", "line" & vbLf & "break"))
        Assert.Null(Desktop.CheckPassword("longenough", "longenough"))
    End Sub

End Class

Public Class CommandTests

    <Theory>
    <InlineData("rm -rf /var/www", True)>
    <InlineData("sudo rm -r old", True)>
    <InlineData("rm -f -R x", True)>
    <InlineData("rm --recursive x", True)>
    <InlineData("sudo reboot", True)>
    <InlineData("shutdown -h now", True)>
    <InlineData("sudo systemctl stop ssh", True)>
    <InlineData("sudo iptables -F", True)>
    <InlineData("dd if=x.img of=/dev/sda", True)>
    <InlineData("rm -f report.txt", False)>
    <InlineData("rm notes.txt", False)>
    <InlineData("df -h", False)>
    <InlineData("sudo apt update", False)>
    <InlineData("sudo systemctl restart nginx", False)>
    <InlineData("ls -la /var/log", False)>
    Public Sub Flags_risky_commands(cmd As String, risky As Boolean)
        Assert.Equal(risky, Commands.DangerReason(cmd) IsNot Nothing)
    End Sub

    <Fact>
    Public Sub Run_uses_saved_folder_and_merges_errors()
        Dim s = Commands.BuildRun("/var/my logs", "ls")
        Assert.Contains("cd '/var/my logs' 2>/dev/null || cd", s)
        Assert.Contains("ls" & vbLf & ") 2>&1 </dev/null", s)
        Assert.StartsWith("export TERM=dumb", s)
        Assert.Contains("; cd" & vbLf & "(", Commands.BuildRun("", "ls"))
    End Sub

    <Fact>
    Public Sub Cd_is_detected_only_when_plain()
        Assert.Equal("cd '/etc' 2>/dev/null || cd && cd nginx 2>&1 && pwd", Commands.BuildCd("/etc", "cd nginx"))
        Assert.Equal("cd && cd 2>&1 && pwd", Commands.BuildCd("", "cd"))
        Assert.Null(Commands.BuildCd("", "cd /tmp && ls"))
        Assert.Null(Commands.BuildCd("", "cdrecord"))
        Assert.Null(Commands.BuildCd("", "ls"))
    End Sub

    <Fact>
    Public Sub Strips_colour_codes()
        Assert.Equal("ok done", Commands.StripAnsi(Chr(27) & "[1;32mok" & Chr(27) & "[0m done"))
    End Sub

    <Fact>
    Public Sub Prompt_path_uses_tilde()
        Assert.Equal("~", Commands.PromptPath("/home/ubuntu", "ubuntu"))
        Assert.Equal("~/apps", Commands.PromptPath("/home/ubuntu/apps", "ubuntu"))
        Assert.Equal("/etc", Commands.PromptPath("/etc", "ubuntu"))
        Assert.Equal("~", Commands.PromptPath("", "ubuntu"))
    End Sub

    <Fact>
    Public Sub Known_hosts_line_format()
        Assert.Equal("1.2.3.4 ssh-ed25519 AAAA", Commands.KnownHostsLine("1.2.3.4", 22, "ssh-ed25519", "AAAA"))
        Assert.Equal("[1.2.3.4]:2222 ssh-ed25519 AAAA", Commands.KnownHostsLine(" 1.2.3.4 ", 2222, "ssh-ed25519", "AAAA"))
    End Sub

    <Fact>
    Public Sub Remote_paths()
        Assert.Equal("/home/ubuntu/a.txt", RemotePath.Join("/home/ubuntu", "a.txt"))
        Assert.Equal("/a", RemotePath.Join("/", "a"))
        Assert.Equal("/home", RemotePath.Parent("/home/ubuntu"))
        Assert.Equal("/", RemotePath.Parent("/home"))
        Assert.Equal("/", RemotePath.Parent("/"))
        Assert.False(RemotePath.IsValidName("a/b"))
        Assert.False(RemotePath.IsValidName(".."))
        Assert.True(RemotePath.IsValidName("νέος φάκελος"))
        Assert.Equal(3, RemotePath.Crumbs("/home/ubuntu").Count)
    End Sub

    <Fact>
    Public Sub Clone_copies_quick_commands()
        Dim p As New ServerProfile
        p.QuickCommands.Add(New QuickCommand With {.Name = "a", .Command = "ls"})
        Dim c = p.Clone()
        c.QuickCommands(0).Name = "b"
        c.QuickCommands.Add(New QuickCommand)
        Assert.Equal("a", p.QuickCommands(0).Name)
        Assert.Single(p.QuickCommands)
    End Sub

End Class

Public Class ToolsTests

    Private Const ReleaseJson As String = "{""tag_name"":""10.4.0.0p1-Preview"",""assets"":[" &
        "{""name"":""OpenSSH-Win64.zip"",""size"":6021393,""digest"":""sha256:B67FF8BECD203502190EC42AC7787C24C2CD3325ED7700485FE7A1C83D2A7957""," &
        """browser_download_url"":""https://github.com/PowerShell/Win32-OpenSSH/releases/download/10.4.0.0p1-Preview/OpenSSH-Win64.zip""}," &
        "{""name"":""OpenSSH-ARM64.zip"",""size"":1,""browser_download_url"":""https://github.com/PowerShell/Win32-OpenSSH/releases/download/x/OpenSSH-ARM64.zip""}," &
        "{""name"":""OpenSSH-Win32.zip"",""size"":1,""digest"":""sha256:" & "aa" & """,""browser_download_url"":""https://github.com/PowerShell/Win32-OpenSSH/releases/download/x/OpenSSH-Win32.zip""}," &
        "{""name"":""Evil.zip"",""size"":1,""digest"":""sha256:b67ff8becd203502190ec42ac7787c24c2cd3325ed7700485fe7a1c83d2a7957"",""browser_download_url"":""https://evil.example/OpenSSH-Win64.zip""}" &
        "]}"

    <Fact>
    Public Sub Finds_asset_with_checksum()
        Dim a = ToolsCatalog.FindAsset(ReleaseJson, "OpenSSH-Win64.zip")
        Assert.NotNull(a)
        Assert.Equal("b67ff8becd203502190ec42ac7787c24c2cd3325ed7700485fe7a1c83d2a7957", a.Sha256)
        Assert.Equal(6021393L, a.Size)
        Assert.Equal("10.4.0.0p1-Preview", a.Tag)
    End Sub

    <Fact>
    Public Sub Refuses_missing_or_bad_checksum_and_foreign_hosts()
        Assert.Null(ToolsCatalog.FindAsset(ReleaseJson, "OpenSSH-ARM64.zip"))
        Assert.Null(ToolsCatalog.FindAsset(ReleaseJson, "OpenSSH-Win32.zip"))
        Assert.Null(ToolsCatalog.FindAsset(ReleaseJson, "Evil.zip"))
        Assert.Null(ToolsCatalog.FindAsset(ReleaseJson, "Nope.zip"))
    End Sub

    <Fact>
    Public Sub Picks_zip_for_processor()
        Assert.Equal("OpenSSH-Win64.zip", ToolsCatalog.OpenSshAssetName(Runtime.InteropServices.Architecture.X64))
        Assert.Equal("OpenSSH-ARM64.zip", ToolsCatalog.OpenSshAssetName(Runtime.InteropServices.Architecture.Arm64))
    End Sub

    <Fact>
    Public Sub Zip_entries_lose_top_folder_and_cannot_escape()
        Dim sep = IO.Path.DirectorySeparatorChar
        Assert.Equal("ssh.exe", ToolsCatalog.ExtractTarget("OpenSSH-Win64/ssh.exe"))
        Assert.Equal("sub" & sep & "a.dll", ToolsCatalog.ExtractTarget("OpenSSH-Win64\sub\a.dll"))
        Assert.Null(ToolsCatalog.ExtractTarget("OpenSSH-Win64/"))
        Assert.Null(ToolsCatalog.ExtractTarget("OpenSSH-Win64/../../evil.exe"))
        Assert.Null(ToolsCatalog.ExtractTarget("OpenSSH-Win64/C:/evil.exe"))
    End Sub

    <Fact>
    Public Sub Tools_live_next_to_the_app()
        Dim app = IO.Path.Combine("x", "app")
        Assert.Equal(IO.Path.Combine(app, "tools", "OpenSSH"), ToolsCatalog.OpenSshDir(app))
    End Sub

End Class

Public Class UpdateTests

    <Theory>
    <InlineData("1.2.1", "1.3.0", True)>
    <InlineData("1.2.1", "v1.3.0", True)>
    <InlineData("1.9.0", "1.10.0", True)>
    <InlineData("1.3.0", "1.3.0", False)>
    <InlineData("1.3.0", "1.2.9", False)>
    <InlineData("1.3.0", "nightly", False)>
    Public Sub Compares_versions_numerically(current As String, tag As String, newer As Boolean)
        Assert.Equal(newer, UpdateInfo.IsNewer(Version.Parse(current), tag))
    End Sub

    <Fact>
    Public Sub Assembly_version_with_revision_is_not_older_than_same_tag()
        Assert.False(UpdateInfo.IsNewer(New Version(1, 3, 0, 0), "1.3.0"))
    End Sub

    Private Const Release As String = "{""tag_name"":""1.3.0"",""body"":""- Νέο\n\n**Λήψη:** κάτι"",""html_url"":""https://github.com/polemarxos/Oracle-Server-Dashboard/releases/tag/1.3.0"",""assets"":[" &
        "{""name"":""OracleServerDashboard.exe"",""browser_download_url"":""https://github.com/polemarxos/Oracle-Server-Dashboard/releases/download/1.3.0/OracleServerDashboard.exe""}," &
        "{""name"":""SHA256SUMS.txt"",""browser_download_url"":""https://github.com/polemarxos/Oracle-Server-Dashboard/releases/download/1.3.0/SHA256SUMS.txt""}," &
        "{""name"":""OracleServerDashboard-standalone.exe"",""browser_download_url"":""https://evil.example/x.exe""}]}"

    <Fact>
    Public Sub Parses_release_and_keeps_only_this_repos_downloads()
        Dim r = UpdateInfo.ParseRelease(Release)
        Assert.Equal(New Version(1, 3, 0), r.Version)
        Assert.True(r.Assets.ContainsKey("OracleServerDashboard.exe"))
        Assert.True(r.Assets.ContainsKey("SHA256SUMS.txt"))
        Assert.False(r.Assets.ContainsKey("OracleServerDashboard-standalone.exe"))
        Assert.Equal("- Νέο", UpdateInfo.CleanNotes(r.Notes))
    End Sub

    <Fact>
    Public Sub Ignores_drafts_prereleases_and_bad_tags()
        Assert.Null(UpdateInfo.ParseRelease("{""tag_name"":""1.4.0"",""prerelease"":true,""assets"":[]}"))
        Assert.Null(UpdateInfo.ParseRelease("{""tag_name"":""1.4.0"",""draft"":true,""assets"":[]}"))
        Assert.Null(UpdateInfo.ParseRelease("{""tag_name"":""latest"",""assets"":[]}"))
    End Sub

    <Fact>
    Public Sub Parses_checksum_file_like_the_workflow_writes_it()
        Dim h = New String("a"c, 64)
        Dim d = UpdateInfo.ParseSums(h & "  OracleServerDashboard.exe" & vbCrLf & "junk" & vbCrLf & New String("B"c, 64) & " *OracleServerDashboard-standalone.exe")
        Assert.Equal(h, d("OracleServerDashboard.exe"))
        Assert.Equal(New String("b"c, 64), d("OracleServerDashboard-standalone.exe"))
    End Sub

    <Fact>
    Public Sub Edition_picks_the_same_kind_of_exe()
        Assert.Equal("OracleServerDashboard.exe", UpdateInfo.AssetNameFor("fd"))
        Assert.Equal("OracleServerDashboard-standalone.exe", UpdateInfo.AssetNameFor("standalone"))
    End Sub

    <Fact>
    Public Sub Signature_check_accepts_only_the_right_key_and_data()
        Using key = Security.Cryptography.ECDsa.Create(Security.Cryptography.ECCurve.NamedCurves.nistP256),
              other = Security.Cryptography.ECDsa.Create(Security.Cryptography.ECCurve.NamedCurves.nistP256)
            Dim data = Text.Encoding.UTF8.GetBytes("abc  OracleServerDashboard.exe" & vbLf)
            Dim sig = key.SignData(data, Security.Cryptography.HashAlgorithmName.SHA256, Security.Cryptography.DSASignatureFormat.Rfc3279DerSequence)
            Dim pub = key.ExportSubjectPublicKeyInfoPem()
            Assert.True(UpdateInfo.VerifySignature(data, sig, pub))
            Assert.False(UpdateInfo.VerifySignature(Text.Encoding.UTF8.GetBytes("tampered"), sig, pub))
            Assert.False(UpdateInfo.VerifySignature(data, sig, other.ExportSubjectPublicKeyInfoPem()))
            Assert.False(UpdateInfo.VerifySignature(data, sig, ""))
            Assert.False(UpdateInfo.VerifySignature(data, {1, 2, 3}, pub))
        End Using
    End Sub

End Class

Public Class HardwareTests

    Friend Const Sample As String =
"##LSCPU
Architecture:                aarch64
  CPU op-mode(s):            32-bit, 64-bit
CPU(s):                      2
Vendor ID:                   ARM
  Model name:                Neoverse-N1
    Thread(s) per core:      1
    Core(s) per cluster:     2
L1d cache:                   128 KiB (2 instances)
Hypervisor vendor:           KVM
##MEM
MemTotal:       12010000 kB
SwapTotal:             0 kB
##DMI
sys_vendor=QEMU
product_name=KVM Virtual Machine
product_version=virt-4.2
bios_vendor=
##VIRT
kvm
##LSBLK
NAME=""sda"" SIZE=""50010783744"" MODEL=""BlockVolume    "" ROTA=""1"" TYPE=""disk"" TRAN=""iscsi""
NAME=""loop0"" SIZE=""1000"" MODEL="""" ROTA=""0"" TYPE=""loop"" TRAN=""""
##LINK
lo               UNKNOWN        00:00:00:00:00:00 <LOOPBACK,UP,LOWER_UP>
docker0          DOWN           02:42:ac:11:00:01 <NO-CARRIER,BROADCAST,MULTICAST,UP>
enp0s6           UP             02:00:17:00:aa:bb <BROADCAST,MULTICAST,UP,LOWER_UP>
##ADDR
lo               UNKNOWN        127.0.0.1/8 ::1/128
docker0          DOWN           172.17.0.1/16
enp0s6           UP             10.0.0.5/24 fe80::17ff:fe00:aabb/64
##SPEED
docker0 -1
enp0s6 50000
lo 
##GPU
##OCI
{""shape"": ""VM.Standard.A1.Flex"", ""canonicalRegionName"": ""eu-frankfurt-1"", ""availabilityDomain"": ""xyz:EU-FRANKFURT-1-AD-1"", ""shapeConfig"": {""ocpus"": 2.0, ""memoryInGBs"": 12.0, ""networkingBandwidthInGbps"": 2.0}}
##END
"

    <Fact>
    Public Sub Parses_oracle_arm_vm()
        Dim h = Hardware.Parse(Sample)
        Assert.Equal("aarch64", h.CpuValue("Architecture"))
        Assert.Equal("Neoverse-N1", h.CpuModel)
        Assert.Equal(2, h.Threads)
        Assert.Equal("KVM", h.CpuValue("Hypervisor vendor"))
        Assert.Equal(12010000L, h.MemTotalKb)
        Assert.Equal("QEMU", h.Dmi("sys_vendor"))
        Assert.False(h.Dmi.ContainsKey("bios_vendor"))
        Assert.Equal("kvm", h.Virtualization)
        Assert.Single(h.Disks)
        Assert.Equal("BlockVolume", h.Disks(0).Model)
        Assert.Equal(50010783744L, h.Disks(0).SizeBytes)
        Assert.Equal("Δίσκος δικτύου", h.Disks(0).Kind)
    End Sub

    <Fact>
    Public Sub Network_skips_loopback_and_lists_real_first()
        Dim h = Hardware.Parse(Sample)
        Assert.Equal({"enp0s6", "docker0"}, h.Network.Select(Function(n) n.Name).ToArray())
        Assert.Equal({"10.0.0.5/24"}, h.Network(0).Addresses.ToArray())
        Assert.Equal(50000, h.Network(0).SpeedMbps)
        Assert.Equal(0, h.Network(1).SpeedMbps)
        Assert.Equal("02:00:17:00:aa:bb", h.Network(0).Mac)
    End Sub

    <Fact>
    Public Sub Reads_oracle_shape()
        Dim h = Hardware.Parse(Sample)
        Assert.True(h.IsOracleCloud)
        Assert.Equal("VM.Standard.A1.Flex", h.OciShape)
        Assert.Equal(2.0, h.OciOcpus)
        Assert.Equal(12.0, h.OciMemoryGb)
        Assert.Equal("eu-frankfurt-1", h.OciRegion)
        Assert.Equal("Ampere ARM", Hardware.DescribeShape(h.OciShape))
    End Sub

    <Fact>
    Public Sub Not_oracle_when_metadata_missing_or_html()
        Dim h = Hardware.Parse(Sample.Replace("{""shape""", "<html>{""shape"""))
        Assert.False(h.IsOracleCloud)
    End Sub

    <Fact>
    Public Sub Real_linux_hardware_command_parses()
        If Not OperatingSystem.IsLinux() Then Return
        Dim psi As New Diagnostics.ProcessStartInfo("/bin/sh", {"-c", Hardware.Command}) With {.RedirectStandardOutput = True, .UseShellExecute = False}
        Dim output As String
        Using p = Diagnostics.Process.Start(psi)
            output = p.StandardOutput.ReadToEnd()
            p.WaitForExit()
        End Using
        Dim h = Hardware.Parse(output)
        Assert.True(h.MemTotalKb > 0)
    End Sub

End Class

Public Class AddonManifestTests

    Private Const Good As String = "{ ""id"": ""ws-command"", ""name"": ""WS Command"", ""version"": ""1.2.0"", ""author"": ""polemarxos"", ""description"": ""Server control"", ""entry"": ""WsCommand.dll"", ""sdk"": 1, ""minAppVersion"": ""1.4.0"", }"

    <Fact>
    Public Sub Parses_valid_manifest_with_trailing_comma()
        Dim m = AddonManifests.Parse(Good)
        Assert.Equal("ws-command", m.Id)
        Assert.Equal("WS Command", m.Name)
        Assert.Equal(New Version(1, 2, 0), m.Version)
        Assert.Equal("WsCommand.dll", m.Entry)
        Assert.Equal(1, m.Sdk)
        Assert.Equal(New Version(1, 4, 0), m.MinAppVersion)
    End Sub

    <Theory>
    <InlineData("""id"": ""ws-command""", """id"": ""WS Command""")>
    <InlineData("""id"": ""ws-command""", """id"": ""../x""")>
    <InlineData("""entry"": ""WsCommand.dll""", """entry"": ""..\\evil.dll""")>
    <InlineData("""entry"": ""WsCommand.dll""", """entry"": ""sub/WsCommand.dll""")>
    <InlineData("""entry"": ""WsCommand.dll""", """entry"": ""WsCommand.exe""")>
    <InlineData("""version"": ""1.2.0""", """version"": ""latest""")>
    <InlineData("""sdk"": 1", """sdk"": 0")>
    <InlineData("""name"": ""WS Command""", """name"": """"")>
    Public Sub Rejects_bad_fields(find As String, replacement As String)
        Assert.Throws(Of FormatException)(Function() AddonManifests.Parse(Good.Replace(find, replacement)))
    End Sub

    <Fact>
    Public Sub Rejects_non_json()
        Assert.Throws(Of FormatException)(Function() AddonManifests.Parse("not json"))
    End Sub

    <Fact>
    Public Sub Compatibility_checks_sdk_and_app_version()
        Dim m = AddonManifests.Parse(Good)
        Assert.Null(AddonManifests.Incompatibility(m, New Version(1, 4, 0, 0), 1))
        Assert.NotNull(AddonManifests.Incompatibility(m, New Version(1, 3, 1), 1))
        Assert.NotNull(AddonManifests.Incompatibility(AddonManifests.Parse(Good.Replace("""sdk"": 1", """sdk"": 2")), New Version(9, 0, 0), 1))
    End Sub

    <Fact>
    Public Sub Finds_root_of_flat_or_nested_zip()
        Assert.Equal("", AddonManifests.FindRoot({"addon.json", "WsCommand.dll"}))
        Assert.Equal("WsCommand/", AddonManifests.FindRoot({"WsCommand/", "WsCommand/addon.json", "WsCommand/WsCommand.dll"}))
        Assert.Null(AddonManifests.FindRoot({"WsCommand.dll"}))
        Assert.Null(AddonManifests.FindRoot({"a/addon.json", "b/addon.json"}))
        Assert.Null(AddonManifests.FindRoot({"a/b/addon.json"}))
    End Sub

    <Fact>
    Public Sub Maps_entries_safely()
        Dim sep = IO.Path.DirectorySeparatorChar
        Assert.Equal("WsCommand.dll", AddonManifests.MapEntry("WsCommand/WsCommand.dll", "WsCommand/"))
        Assert.Equal("lib" & sep & "x.dll", AddonManifests.MapEntry("lib\x.dll", ""))
        Assert.Null(AddonManifests.MapEntry("Other/x.dll", "WsCommand/"))
        Assert.Null(AddonManifests.MapEntry("WsCommand/../evil.dll", "WsCommand/"))
        Assert.Null(AddonManifests.MapEntry("C:/evil.dll", ""))
        Assert.Null(AddonManifests.MapEntry("WsCommand/sub/", "WsCommand/"))
    End Sub

End Class

Public Class AddonUpdateTests

    Private Shared ReadOnly Src As New AddonUpdateSource With {.Repo = "polemarxos/Oracle-Server-Dashboard-Addons", .Asset = "WsAgora.zip", .TagPrefix = "ws-agora-"}
    Private Const R As String = "https://github.com/polemarxos/Oracle-Server-Dashboard-Addons/releases/download/"
    Private Const A As String = "https://api.github.com/repos/polemarxos/Oracle-Server-Dashboard-Addons/releases/assets/"

    Private Shared Function Rel(tag As String, Optional assets As String = Nothing, Optional draft As Boolean = False, Optional pre As Boolean = False) As String
        Dim assetJson = If(assets, $"{{""name"":""WsAgora.zip"",""size"":10,""url"":""{A}1"",""browser_download_url"":""{R}{tag}/WsAgora.zip"",""digest"":""sha256:{New String("c"c, 64)}""}}," &
                            $"{{""name"":""SHA256SUMS.txt"",""url"":""{A}2"",""browser_download_url"":""{R}{tag}/SHA256SUMS.txt""}}")
        Return $"{{""tag_name"":""{tag}"",""draft"":{draft.ToString().ToLower()},""prerelease"":{pre.ToString().ToLower()},""body"":""notes {tag}"",""assets"":[{assetJson}]}}"
    End Function

    <Fact>
    Public Sub Picks_newest_release_of_this_addon_only()
        Dim json = "[" & String.Join(",", {Rel("hello-9.0.0"), Rel("ws-agora-1.0.2"), Rel("ws-agora-1.1.0", draft:=True), Rel("ws-agora-1.0.10"), Rel("ws-agora-2.0.0", pre:=True), Rel("ws-agora-1.0.1")}) & "]"
        Dim u = AddonUpdates.FindUpdate(json, Src, New Version(1, 0, 1))
        Assert.NotNull(u)
        Assert.Equal(New Version(1, 0, 10), u.Version)
        Assert.Equal("ws-agora-1.0.10", u.Tag)
        Assert.Equal(A & "1", u.ApiUrl)
        Assert.Equal(A & "2", u.SumsApiUrl)
        Assert.Equal(New String("c"c, 64), u.Digest)
    End Sub

    <Fact>
    Public Sub Nothing_when_up_to_date()
        Assert.Null(AddonUpdates.FindUpdate("[" & Rel("ws-agora-1.0.1") & "]", Src, New Version(1, 0, 1, 0)))
    End Sub

    <Fact>
    Public Sub Skips_releases_without_zip_checksum_or_from_other_repos()
        Dim noSum = Rel("ws-agora-1.2.0", $"{{""name"":""WsAgora.zip"",""url"":""{A}5"",""browser_download_url"":""{R}x/WsAgora.zip""}}")
        Dim foreign = Rel("ws-agora-1.3.0", $"{{""name"":""WsAgora.zip"",""url"":""https://api.github.com/repos/evil/x/releases/assets/1"",""browser_download_url"":""https://github.com/evil/x/releases/download/a/WsAgora.zip"",""digest"":""sha256:{New String("a"c, 64)}""}}")
        Assert.Null(AddonUpdates.FindUpdate("[" & noSum & "," & foreign & "]", Src, New Version(1, 0, 0)))
    End Sub

    <Theory>
    <InlineData("ws-agora-1.2.3", "ws-agora-", "1.2.3")>
    <InlineData("ws-agora-v1.2", "ws-agora-", "1.2.0")>
    <InlineData("1.4.0", "", "1.4.0")>
    <InlineData("hello-1.0.0", "ws-agora-", Nothing)>
    <InlineData("ws-agora-latest", "ws-agora-", Nothing)>
    Public Sub Reads_version_from_tag(tag As String, prefix As String, expected As String)
        Dim v = AddonUpdates.TagVersion(tag, prefix)
        If expected Is Nothing Then
            Assert.Null(v)
        Else
            Assert.Equal(Version.Parse(expected), v)
        End If
    End Sub

    <Fact>
    Public Sub Expected_hash_prefers_sums_and_detects_disagreement()
        Dim r As New AddonRelease With {.Digest = New String("c"c, 64)}
        Assert.Equal(New String("c"c, 64), AddonUpdates.ExpectedHash(r, New String("c"c, 64) & "  WsAgora.zip", "WsAgora.zip"))
        Assert.Equal(New String("c"c, 64), AddonUpdates.ExpectedHash(r, Nothing, "WsAgora.zip"))
        Assert.Throws(Of InvalidOperationException)(Function() AddonUpdates.ExpectedHash(r, New String("d"c, 64) & "  WsAgora.zip", "WsAgora.zip"))
        Assert.Throws(Of InvalidOperationException)(Function() AddonUpdates.ExpectedHash(r, New String("c"c, 64) & "  Other.zip", "WsAgora.zip"))
        Assert.Throws(Of InvalidOperationException)(Function() AddonUpdates.ExpectedHash(New AddonRelease(), Nothing, "WsAgora.zip"))
    End Sub

    <Fact>
    Public Sub Manifest_reads_and_checks_update_section()
        Dim baseJson = "{""id"":""ws-agora"",""name"":""WS"",""version"":""1.0.1"",""entry"":""WsAgora.dll"",""sdk"":1,""update"":{""repo"":""REPO"",""asset"":""WsAgora.zip"",""tagPrefix"":""ws-agora-""}}"
        Dim m = AddonManifests.Parse(baseJson.Replace("REPO", "polemarxos/Oracle-Server-Dashboard-Addons"))
        Assert.Equal("polemarxos/Oracle-Server-Dashboard-Addons", m.Update.Repo)
        Assert.Equal("ws-agora-", m.Update.TagPrefix)
        Assert.Throws(Of FormatException)(Function() AddonManifests.Parse(baseJson.Replace("REPO", "https://github.com/x/y")))
        Assert.Throws(Of FormatException)(Function() AddonManifests.Parse(baseJson.Replace("WsAgora.zip", "../x.zip")))
        Assert.Null(AddonManifests.Parse(baseJson.Replace(",""update"":{""repo"":""REPO"",""asset"":""WsAgora.zip"",""tagPrefix"":""ws-agora-""}", "")).Update)
    End Sub

End Class
