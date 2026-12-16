Option Strict On
Option Explicit On

Imports System.Globalization

Namespace Core

    ''' <summary>
    ''' Builds the commands sent to the server and turns their output into objects.
    ''' Everything is read in one SSH command per poll, so the server does very little work.
    ''' </summary>
    Public Module MetricsParser

        Public Const PollScript As String =
            "export LC_ALL=C; " &
            "echo '##STAT'; grep '^cpu' /proc/stat; " &
            "echo '##MEM'; grep -E '^(MemTotal|MemAvailable|SwapTotal|SwapFree):' /proc/meminfo; " &
            "echo '##UP'; cat /proc/uptime; " &
            "echo '##LOAD'; cat /proc/loadavg; " &
            "echo '##DF'; df -P -B1 -x tmpfs -x devtmpfs -x overlay -x squashfs -x efivarfs 2>/dev/null; " &
            "echo '##NET'; cat /proc/net/dev; " &
            "echo '##HOST'; hostname; uname -r; " &
            "echo '##OS'; (. /etc/os-release 2>/dev/null && echo ""$PRETTY_NAME""); " &
            "echo '##FAILED'; systemctl --failed --no-legend --plain --no-pager 2>/dev/null; " &
            "echo '##END'"

        Private ReadOnly Inv As CultureInfo = CultureInfo.InvariantCulture

        ''' <summary>Splits the poll output into named sections (##NAME lines).</summary>
        Public Function SplitSections(text As String) As Dictionary(Of String, List(Of String))
            Dim result As New Dictionary(Of String, List(Of String))(StringComparer.Ordinal)
            Dim current As List(Of String) = Nothing
            For Each rawLine In (If(text, "")).Replace(vbCr, "").Split(ControlChars.Lf)
                If rawLine.StartsWith("##", StringComparison.Ordinal) Then
                    current = New List(Of String)
                    result(rawLine.Substring(2).Trim()) = current
                ElseIf current IsNot Nothing AndAlso rawLine.Trim().Length > 0 Then
                    current.Add(rawLine)
                End If
            Next
            Return result
        End Function

        Public Function Parse(text As String) As Snapshot
            Dim s As New Snapshot With {.TakenAt = DateTime.Now}
            Dim sec = SplitSections(text)
            If Not sec.ContainsKey("END") Then
                Throw New FormatException("Η απάντηση του server ήταν ελλιπής.")
            End If

            ParseStat(Get_(sec, "STAT"), s)
            ParseMem(Get_(sec, "MEM"), s)

            Dim up = Get_(sec, "UP")
            If up.Count > 0 Then s.UptimeSeconds = ToDouble(Tokens(up(0)).FirstOrDefault())

            Dim load = Get_(sec, "LOAD")
            If load.Count > 0 Then
                Dim t = Tokens(load(0))
                If t.Length >= 3 Then
                    s.Load1 = ToDouble(t(0)) : s.Load5 = ToDouble(t(1)) : s.Load15 = ToDouble(t(2))
                End If
            End If

            s.Disks = ParseDf(Get_(sec, "DF"))
            ParseNet(Get_(sec, "NET"), s)

            Dim host = Get_(sec, "HOST")
            If host.Count > 0 Then s.Hostname = host(0).Trim()
            If host.Count > 1 Then s.Kernel = host(1).Trim()
            Dim os = Get_(sec, "OS")
            If os.Count > 0 Then s.OsName = os(0).Trim()

            For Each l In Get_(sec, "FAILED")
                Dim t = Tokens(CleanBullet(l))
                If t.Length > 0 Then s.FailedUnits.Add(t(0))
            Next
            Return s
        End Function

        Private Sub ParseStat(lines As List(Of String), s As Snapshot)
            For Each l In lines
                Dim t = Tokens(l)
                If t.Length = 0 Then Continue For
                If t(0) = "cpu" Then
                    ' user nice system idle iowait irq softirq steal (guest is already inside user)
                    Dim total As Long = 0
                    For i = 1 To Math.Min(8, t.Length - 1)
                        total += ToLong(t(i))
                    Next
                    s.CpuTotal = total
                    s.CpuIdle = If(t.Length > 4, ToLong(t(4)), 0) + If(t.Length > 5, ToLong(t(5)), 0)
                ElseIf t(0).StartsWith("cpu", StringComparison.Ordinal) Then
                    s.CpuCores += 1
                End If
            Next
        End Sub

        Private Sub ParseMem(lines As List(Of String), s As Snapshot)
            For Each l In lines
                Dim t = Tokens(l)
                If t.Length < 2 Then Continue For
                Dim v = ToLong(t(1))
                Select Case t(0)
                    Case "MemTotal:" : s.MemTotalKb = v
                    Case "MemAvailable:" : s.MemAvailableKb = v
                    Case "SwapTotal:" : s.SwapTotalKb = v
                    Case "SwapFree:" : s.SwapFreeKb = v
                End Select
            Next
        End Sub

        Public Function ParseDf(lines As List(Of String)) As List(Of DiskInfo)
            Dim list As New List(Of DiskInfo)
            For Each l In lines
                Dim t = Tokens(l)
                If t.Length < 6 OrElse t(0) = "Filesystem" Then Continue For
                Dim size = ToLong(t(1))
                If size <= 0 Then Continue For
                list.Add(New DiskInfo With {
                    .Device = t(0),
                    .SizeBytes = size,
                    .UsedBytes = ToLong(t(2)),
                    .AvailBytes = ToLong(t(3)),
                    .Mount = String.Join(" ", t.Skip(5))
                })
            Next
            ' Same device mounted many times (snap, bind mounts): keep the shortest mount path.
            Return list.GroupBy(Function(d) d.Device) _
                       .Select(Function(g) g.OrderBy(Function(d) d.Mount.Length).First()) _
                       .OrderBy(Function(d) d.Mount, StringComparer.Ordinal) _
                       .ToList()
        End Function

        Private Sub ParseNet(lines As List(Of String), s As Snapshot)
            For Each l In lines
                Dim colon = l.IndexOf(":"c)
                If colon < 0 Then Continue For
                Dim name = l.Substring(0, colon).Trim()
                If name = "lo" Then Continue For
                Dim t = Tokens(l.Substring(colon + 1))
                If t.Length < 9 Then Continue For
                s.NetRxBytes += ToLong(t(0))
                s.NetTxBytes += ToLong(t(8))
            Next
        End Sub

        ''' <summary>CPU % and network speed from two consecutive snapshots.</summary>
        Public Function ComputeRates(prev As Snapshot, cur As Snapshot) As Rates
            Dim r As New Rates
            If prev Is Nothing OrElse cur Is Nothing Then Return r
            Dim dTotal = cur.CpuTotal - prev.CpuTotal
            Dim dIdle = cur.CpuIdle - prev.CpuIdle
            If dTotal > 0 Then r.CpuPercent = Math.Max(0, Math.Min(100, (dTotal - dIdle) * 100.0 / dTotal))
            Dim secs = (cur.TakenAt - prev.TakenAt).TotalSeconds
            If secs > 0.2 Then
                ' Counters reset when the server reboots or an interface restarts: show 0, not a negative speed.
                r.RxBytesPerSec = Math.Max(0, cur.NetRxBytes - prev.NetRxBytes) / secs
                r.TxBytesPerSec = Math.Max(0, cur.NetTxBytes - prev.NetTxBytes) / secs
            End If
            Return r
        End Function

        Public Function Tokens(line As String) As String()
            Return (If(line, "")).Split({" "c, ControlChars.Tab}, StringSplitOptions.RemoveEmptyEntries)
        End Function

        Friend Function CleanBullet(l As String) As String
            Return l.TrimStart(" "c, "●"c, "*"c, "×"c)
        End Function

        Private Function Get_(sec As Dictionary(Of String, List(Of String)), key As String) As List(Of String)
            Dim v As List(Of String) = Nothing
            If sec.TryGetValue(key, v) Then Return v
            Return New List(Of String)
        End Function

        Private Function ToLong(s As String) As Long
            Dim v As Long
            Long.TryParse(s, NumberStyles.Integer, Inv, v)
            Return v
        End Function

        Private Function ToDouble(s As String) As Double
            Dim v As Double
            Double.TryParse(s, NumberStyles.Float, Inv, v)
            Return v
        End Function

    End Module

End Namespace
