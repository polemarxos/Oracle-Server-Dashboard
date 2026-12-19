Option Strict On
Option Explicit On

Imports System.Threading
Imports Renci.SshNet
Imports Renci.SshNet.Common
Imports OracleServerDashboard.Core

Public Class CommandResult
    Public Property ExitCode As Integer
    Public Property Output As String = ""
    Public Property [Error] As String = ""
End Class

Public Class HostKeyChangedException
    Inherits Exception
    Public Sub New(expected As String, actual As String)
        MyBase.New($"Το κλειδί του server άλλαξε!{Environment.NewLine}Αποθηκευμένο: SHA256:{expected}{Environment.NewLine}Τώρα: SHA256:{actual}{Environment.NewLine}{Environment.NewLine}Αν δεν ξαναστήσατε τον server, μπορεί κάποιος να παρεμβάλλεται στη σύνδεση. Η σύνδεση σταμάτησε.")
    End Sub
End Class

''' <summary>
''' One SSH connection, kept open between polls. Commands run on their own channels, so a long
''' command (an install) and the regular polls can run at the same time. File transfers use a
''' separate SFTP connection with the same login and the same host key check.
''' </summary>
Public NotInheritable Class SshSession
    Implements IDisposable

    ''' <summary>Asked the first time we see a server. Return True to trust and save the fingerprint.</summary>
    Public Delegate Function TrustNewHostKey(fingerprint As String) As Boolean

    Private ReadOnly _profile As ServerProfile
    Private ReadOnly _trust As TrustNewHostKey
    Private ReadOnly _connectLock As New Object()
    Private _client As SshClient
    Private _sftp As SftpClient
    Private ReadOnly _forwards As New Dictionary(Of String, ForwardedPortLocal)(StringComparer.OrdinalIgnoreCase)
    Private _hostKeyError As Exception
    Private _disposed As Boolean

    ''' <summary>Set when the profile got a newly trusted host key (caller saves profiles.json once).</summary>
    Public Property ProfileChanged As Boolean

    Public Sub New(profile As ServerProfile, trust As TrustNewHostKey)
        _profile = profile
        _trust = trust
    End Sub

    Public ReadOnly Property IsConnected As Boolean
        Get
            Dim c = _client
            Return c IsNot Nothing AndAlso c.IsConnected
        End Get
    End Property

    ' ---------------- commands ----------------

    Public Function RunAsync(command As String, timeout As TimeSpan, ct As CancellationToken) As Task(Of CommandResult)
        Return Task.Run(Function()
                            Dim client = GetClient()
                            Try
                                Using cmd = client.CreateCommand(command)
                                    cmd.CommandTimeout = timeout
                                    cmd.Execute()
                                    Dim exitObj As Object = cmd.ExitStatus
                                    Return New CommandResult With {
                                        .ExitCode = If(exitObj Is Nothing, -1, CInt(exitObj)),
                                        .Output = If(cmd.Result, ""),
                                        .Error = If(cmd.Error, "")}
                                End Using
                            Catch ex As Exception When IsConnectionProblem(ex)
                                DropClient(client)
                                Throw
                            End Try
                        End Function, ct)
    End Function

    ''' <summary>Runs a command and hands its output over piece by piece while it runs. Returns the exit code.</summary>
    Public Function RunStreamingAsync(command As String, onOutput As Action(Of String), ct As CancellationToken) As Task(Of Integer)
        Return Task.Run(Async Function()
                            Dim client = GetClient()
                            Try
                                Using cmd = client.CreateCommand(command)
                                    Dim exec = cmd.ExecuteAsync(ct)
                                    Dim reader = Task.Run(Sub() Pump(cmd.OutputStream, onOutput))
                                    Dim failure As Exception = Nothing
                                    Try
                                        Await exec.ConfigureAwait(False)
                                    Catch ex As Exception
                                        failure = ex
                                    End Try
                                    ' The stream ends with the command; don't hang if a cancelled channel leaves it open.
                                    Await Task.WhenAny(reader, Task.Delay(3000)).ConfigureAwait(False)
                                    If failure IsNot Nothing Then Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure)
                                    Dim exitObj As Object = cmd.ExitStatus
                                    Return If(exitObj Is Nothing, -1, CInt(exitObj))
                                End Using
                            Catch ex As Exception When IsConnectionProblem(ex)
                                DropClient(client)
                                Throw
                            End Try
                        End Function, ct)
    End Function

    Private Shared Sub Pump(stream As IO.Stream, onOutput As Action(Of String))
        Dim buf(16383) As Byte
        Dim chars(16384) As Char
        Dim dec = System.Text.Encoding.UTF8.GetDecoder()
        Try
            Do
                Dim n = stream.Read(buf, 0, buf.Length)
                If n <= 0 Then Exit Do
                Dim c = dec.GetChars(buf, 0, n, chars, 0, False)
                If c > 0 Then onOutput(New String(chars, 0, c))
            Loop
        Catch ex As Exception When TypeOf ex Is ObjectDisposedException OrElse TypeOf ex Is IO.IOException
            ' channel closed
        End Try
    End Sub

    ' ---------------- tunnels (desktop, add-ons) ----------------

    ''' <summary>
    ''' Forwards a local port on 127.0.0.1 to remoteHost:remotePort as seen from the server, through SSH.
    ''' Returns the local port. The same target reuses its tunnel. Nothing is opened on the internet side.
    ''' </summary>
    Public Function StartTunnel(remotePort As Integer, Optional remoteHost As String = "127.0.0.1") As Integer
        If remotePort < 1 OrElse remotePort > 65535 Then Throw New ArgumentOutOfRangeException(NameOf(remotePort))
        If String.IsNullOrWhiteSpace(remoteHost) Then remoteHost = "127.0.0.1"
        SyncLock _connectLock
            Dim client = GetClientLocked()
            Dim key = remoteHost.Trim() & ":" & remotePort
            Dim existing As ForwardedPortLocal = Nothing
            If _forwards.TryGetValue(key, existing) AndAlso existing.IsStarted Then Return CInt(existing.BoundPort)
            Dim fp As New ForwardedPortLocal("127.0.0.1", 0UI, remoteHost.Trim(), CUInt(remotePort))
            AddHandler fp.Exception, Sub(s, e)
                                         ' a broken stream through the tunnel should not crash the app
                                     End Sub
            client.AddForwardedPort(fp)
            fp.Start()
            _forwards(key) = fp
            Return CInt(fp.BoundPort)
        End SyncLock
    End Function

    ' ---------------- files ----------------

    ''' <summary>The SFTP connection, opened on first use and kept for the session.</summary>
    Public Function GetSftp() As SftpClient
        SyncLock _connectLock
            If _disposed Then Throw New ObjectDisposedException(NameOf(SshSession))
            If _sftp IsNot Nothing AndAlso _sftp.IsConnected Then Return _sftp
            DisposeQuietly(_sftp)
            _sftp = Nothing
            Dim s As New SftpClient(BuildConnectionInfo()) With {.KeepAliveInterval = TimeSpan.FromSeconds(30)}
            ConnectChecked(s)
            s.OperationTimeout = TimeSpan.FromSeconds(30)
            _sftp = s
            Return s
        End SyncLock
    End Function

    Public Sub ResetSftp()
        SyncLock _connectLock
            DisposeQuietly(_sftp)
            _sftp = Nothing
        End SyncLock
    End Sub

    ' ---------------- connection ----------------

    Private Function GetClient() As SshClient
        SyncLock _connectLock
            Return GetClientLocked()
        End SyncLock
    End Function

    Private Function GetClientLocked() As SshClient
        If _disposed Then Throw New ObjectDisposedException(NameOf(SshSession))
        If _client IsNot Nothing AndAlso _client.IsConnected Then Return _client
        DisposeClientLocked()
        Dim c As New SshClient(BuildConnectionInfo()) With {.KeepAliveInterval = TimeSpan.FromSeconds(30)}
        ConnectChecked(c)
        _client = c
        Return c
    End Function

    Private Function BuildConnectionInfo() As ConnectionInfo
        Dim methods As New List(Of AuthenticationMethod)
        Dim secretText = Secret.Unprotect(_profile.ProtectedSecret)
        If _profile.Auth = AuthMode.PrivateKey Then
            If String.IsNullOrWhiteSpace(_profile.KeyPath) OrElse Not IO.File.Exists(_profile.KeyPath) Then
                Throw New InvalidOperationException("Δεν βρέθηκε το αρχείο κλειδιού: " & _profile.KeyPath)
            End If
            Dim key = If(secretText.Length > 0, New PrivateKeyFile(_profile.KeyPath, secretText), New PrivateKeyFile(_profile.KeyPath))
            methods.Add(New PrivateKeyAuthenticationMethod(_profile.User, key))
        Else
            methods.Add(New PasswordAuthenticationMethod(_profile.User, secretText))
            Dim kbd As New KeyboardInteractiveAuthenticationMethod(_profile.User)
            AddHandler kbd.AuthenticationPrompt,
                Sub(s, e)
                    For Each p In e.Prompts
                        If p.Request.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0 Then p.Response = secretText
                    Next
                End Sub
            methods.Add(kbd)
        End If
        Return New ConnectionInfo(_profile.Host.Trim(), _profile.Port, _profile.User, methods.ToArray()) With {
            .Timeout = TimeSpan.FromSeconds(10)}
    End Function

    Private Sub ConnectChecked(c As BaseClient)
        _hostKeyError = Nothing
        AddHandler c.HostKeyReceived, AddressOf OnHostKey
        Try
            c.Connect()
        Catch ex As SshConnectionException When _hostKeyError IsNot Nothing
            c.Dispose()
            Throw _hostKeyError
        Catch
            c.Dispose()
            Throw
        End Try
    End Sub

    Private Sub OnHostKey(sender As Object, e As HostKeyEventArgs)
        Dim fp = e.FingerPrintSHA256
        Dim saved = _profile.HostKeySha256
        If String.IsNullOrEmpty(saved) Then
            If _trust IsNot Nothing AndAlso _trust(fp) Then
                _profile.HostKeySha256 = fp
                RememberKey(e)
                e.CanTrust = True
            Else
                _hostKeyError = New OperationCanceledException("Η σύνδεση ακυρώθηκε: δεν εμπιστευτήκατε το κλειδί του server.")
                e.CanTrust = False
            End If
        ElseIf String.Equals(saved, fp, StringComparison.Ordinal) Then
            ' Profiles from 1.0.0 have only the fingerprint: keep the key too, for the terminal.
            If String.IsNullOrEmpty(_profile.HostKeyBase64) Then RememberKey(e)
            e.CanTrust = True
        Else
            _hostKeyError = New HostKeyChangedException(saved, fp)
            e.CanTrust = False
        End If
    End Sub

    Private Sub RememberKey(e As HostKeyEventArgs)
        _profile.HostKeyAlgorithm = e.HostKeyName
        _profile.HostKeyBase64 = Convert.ToBase64String(e.HostKey)
        ProfileChanged = True
    End Sub

    Private Shared Function IsConnectionProblem(ex As Exception) As Boolean
        Return TypeOf ex Is SshConnectionException OrElse TypeOf ex Is System.Net.Sockets.SocketException OrElse
               TypeOf ex Is SshOperationTimeoutException OrElse TypeOf ex Is ObjectDisposedException
    End Function

    Private Sub DropClient(broken As SshClient)
        SyncLock _connectLock
            If _client Is broken Then DisposeClientLocked()
        End SyncLock
    End Sub

    Private Sub DisposeClientLocked()
        For Each fp In _forwards.Values
            Try
                fp.Stop()
            Catch
            End Try
        Next
        _forwards.Clear()
        Dim c = _client
        _client = Nothing
        If c Is Nothing Then Return
        Try
            If c.IsConnected Then c.Disconnect()
        Catch
        End Try
        DisposeQuietly(c)
    End Sub

    Private Shared Sub DisposeQuietly(d As IDisposable)
        Try
            d?.Dispose()
        Catch
        End Try
    End Sub

    Public Sub Dispose() Implements IDisposable.Dispose
        SyncLock _connectLock
            _disposed = True
            DisposeClientLocked()
            DisposeQuietly(_sftp)
            _sftp = Nothing
        End SyncLock
    End Sub

End Class
