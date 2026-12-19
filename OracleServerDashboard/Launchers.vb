Option Strict On
Option Explicit On

Imports System.IO
Imports System.Security.AccessControl
Imports System.Security.Cryptography
Imports System.Security.Principal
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
    ''' <param name="ssh">ssh.exe to use (tools\OpenSSH or the one in Windows), see Tools.FindSsh.</param>
    Public Sub OpenTerminal(ssh As String, p As ServerProfile, allProfiles As IEnumerable(Of ServerProfile))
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
            sshArgs.AddRange({"-i", PrivateKeyForOpenSsh(p.KeyPath), "-o", "IdentitiesOnly=yes"})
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

    ' ---------------- private key for Windows OpenSSH ----------------

    Private Function KeysDir() As String
        Return Path.Combine(Path.GetDirectoryName(ProfileStore.DefaultPath()), "keys")
    End Function

    Private Function KeyCopyPath(keyPath As String) As String
        Dim id = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(keyPath).ToLowerInvariant()))).Substring(0, 16).ToLowerInvariant()
        Return Path.Combine(KeysDir(), id & ".key")
    End Function

    ''' <summary>
    ''' Windows OpenSSH refuses a private key that other users can read ("UNPROTECTED PRIVATE KEY FILE"),
    ''' which is how keys usually are after a download. Instead of changing the user's own file, the
    ''' terminal gets a private copy that only the current Windows user (and SYSTEM) can open.
    ''' The copy is written only when it is missing or the original key changed.
    ''' </summary>
    Public Function PrivateKeyForOpenSsh(keyPath As String) As String
        If String.IsNullOrWhiteSpace(keyPath) OrElse Not File.Exists(keyPath) Then
            Throw New InvalidOperationException("Δεν βρέθηκε το αρχείο κλειδιού: " & keyPath)
        End If
        Dim data = File.ReadAllBytes(keyPath)
        Dim dest = KeyCopyPath(keyPath)
        If File.Exists(dest) Then
            Try
                If File.ReadAllBytes(dest).AsSpan().SequenceEqual(data) Then Return dest
            Catch ex As IOException
            End Try
            File.Delete(dest)
        End If

        Dim user = WindowsIdentity.GetCurrent().User
        Dim system As New SecurityIdentifier(WellKnownSidType.LocalSystemSid, Nothing)

        Dim dirSec As New DirectorySecurity()
        dirSec.SetAccessRuleProtection(True, False)
        For Each sid In {user, system}
            dirSec.AddAccessRule(New FileSystemAccessRule(sid, FileSystemRights.FullControl,
                                 InheritanceFlags.ContainerInherit Or InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow))
        Next
        Dim dirInfo As New DirectoryInfo(KeysDir())
        If dirInfo.Exists Then
            dirInfo.SetAccessControl(dirSec)
        Else
            dirInfo.Create(dirSec)
        End If

        ' The file is created with its final permissions, so it is never readable by others, not even briefly.
        Dim fileSec As New FileSecurity()
        fileSec.SetAccessRuleProtection(True, False)
        fileSec.SetOwner(user)
        For Each sid In {user, system}
            fileSec.AddAccessRule(New FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow))
        Next
        Using fs = New FileInfo(dest).Create(FileMode.CreateNew, FileSystemRights.Write Or FileSystemRights.ReadData, FileShare.None, 4096, FileOptions.None, fileSec)
            fs.Write(data, 0, data.Length)
        End Using
        Return dest
    End Function

    ''' <summary>Removes the terminal's copy of a key (when its server is deleted from the app).</summary>
    Public Sub ForgetKeyCopy(keyPath As String)
        If String.IsNullOrWhiteSpace(keyPath) Then Return
        Try
            Dim f = KeyCopyPath(keyPath)
            If File.Exists(f) Then File.Delete(f)
        Catch
        End Try
    End Sub

    ''' <summary>Opens Remote Desktop to the local end of the SSH tunnel.</summary>
    Public Sub OpenRemoteDesktop(localPort As Integer)
        Dim mstsc = Path.Combine(Environment.SystemDirectory, "mstsc.exe")
        Dim psi As New ProcessStartInfo(mstsc) With {.UseShellExecute = False}
        psi.ArgumentList.Add("/v:127.0.0.1:" & localPort)
        Process.Start(psi)?.Dispose()
    End Sub

End Module
