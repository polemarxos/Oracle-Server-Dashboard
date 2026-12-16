Option Strict On
Option Explicit On

Imports System.IO
Imports OracleServerDashboard.Core

''' <summary>Starts Windows' own tools: the OpenSSH terminal and Remote Desktop.</summary>
Public Module Launchers

    Public Function KnownHostsPath() As String
        Return Path.Combine(Path.GetDirectoryName(ProfileStore.DefaultPath()), "known_hosts")
    End Function

    ''' <summary>
    ''' Writes the host keys the app already trusts, so the terminal checks the same key.
    ''' The file is rewritten only when its content would change.
    ''' </summary>
    Public Sub WriteKnownHosts(profiles As IEnumerable(Of ServerProfile))
        Dim lines = profiles.Where(Function(p) p.HostKeyBase64.Length > 0 AndAlso p.HostKeyAlgorithm.Length > 0).
                             Select(Function(p) Commands.KnownHostsLine(p.Host, p.Port, p.HostKeyAlgorithm, p.HostKeyBase64)).
                             Distinct().ToList()
        Dim content = String.Join(vbLf, lines) & vbLf
        Dim file = KnownHostsPath()
        If IO.File.Exists(file) AndAlso IO.File.ReadAllText(file) = content Then Return
        Directory.CreateDirectory(Path.GetDirectoryName(file))
        IO.File.WriteAllText(file, content)
    End Sub

    ''' <summary>Opens an interactive SSH terminal (Windows Terminal if installed, otherwise a console window).</summary>
    Public Sub OpenTerminal(p As ServerProfile, allProfiles As IEnumerable(Of ServerProfile))
        Dim ssh = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe")
        If Not File.Exists(ssh) Then
            Throw New InvalidOperationException("Δεν βρέθηκε το OpenSSH των Windows." & Environment.NewLine &
                "Ενεργοποιήστε το από Ρυθμίσεις → Σύστημα → Προαιρετικές δυνατότητες → «OpenSSH Client».")
        End If
        If p.HostKeyBase64.Length = 0 Then
            Throw New InvalidOperationException("Συνδεθείτε πρώτα μία φορά από την εφαρμογή, για να ελεγχθεί το κλειδί του server.")
        End If
        WriteKnownHosts(allProfiles)

        Dim sshArgs As New List(Of String) From {
            "-p", p.Port.ToString(),
            "-o", "UserKnownHostsFile=" & KnownHostsPath(),
            "-o", "StrictHostKeyChecking=yes",
            "-o", "ServerAliveInterval=30"}
        If p.Auth = AuthMode.PrivateKey Then
            sshArgs.AddRange({"-i", p.KeyPath, "-o", "IdentitiesOnly=yes"})
        End If
        sshArgs.Add(p.User & "@" & p.Host.Trim())

        Dim wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe")
        Dim psi As ProcessStartInfo
        If File.Exists(wt) Then
            psi = New ProcessStartInfo(wt) With {.UseShellExecute = False}
            psi.ArgumentList.Add("new-tab")
            psi.ArgumentList.Add("--title")
            psi.ArgumentList.Add(p.Name)
            psi.ArgumentList.Add(ssh)
        Else
            psi = New ProcessStartInfo(ssh) With {.UseShellExecute = False, .CreateNoWindow = False}
        End If
        For Each a In sshArgs
            psi.ArgumentList.Add(a)
        Next
        Process.Start(psi)?.Dispose()
    End Sub

    ''' <summary>Opens Remote Desktop to the local end of the SSH tunnel.</summary>
    Public Sub OpenRemoteDesktop(localPort As Integer)
        Dim mstsc = Path.Combine(Environment.SystemDirectory, "mstsc.exe")
        Dim psi As New ProcessStartInfo(mstsc) With {.UseShellExecute = False}
        psi.ArgumentList.Add("/v:127.0.0.1:" & localPort)
        Process.Start(psi)?.Dispose()
    End Sub

End Module
