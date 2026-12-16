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
''' One SSH connection, kept open between polls. Calls are serialised, so a service restart
''' and a poll never run on the channel at the same time.
''' </summary>
Public NotInheritable Class SshSession
    Implements IDisposable

    ''' <summary>Asked the first time we see a server. Return True to trust and save the fingerprint.</summary>
    Public Delegate Function TrustNewHostKey(fingerprint As String) As Boolean

    Private ReadOnly _profile As ServerProfile
    Private ReadOnly _trust As TrustNewHostKey
    Private ReadOnly _lock As New SemaphoreSlim(1, 1)
    Private _client As SshClient
    Private _hostKeyError As Exception

    ''' <summary>Set when the user trusted a new server key during Connect (caller saves the profile).</summary>
    Public Property NewlyTrustedFingerprint As String

    Public Sub New(profile As ServerProfile, trust As TrustNewHostKey)
        _profile = profile
        _trust = trust
    End Sub

    Public ReadOnly Property IsConnected As Boolean
        Get
            Return _client IsNot Nothing AndAlso _client.IsConnected
        End Get
    End Property

    Public Function RunAsync(command As String, timeout As TimeSpan, ct As CancellationToken) As Task(Of CommandResult)
        Return Task.Run(Async Function()
                            Await _lock.WaitAsync(ct).ConfigureAwait(False)
                            Try
                                EnsureConnected()
                                Using cmd = _client.CreateCommand(command)
                                    cmd.CommandTimeout = timeout
                                    cmd.Execute()
                                    Dim exitObj As Object = cmd.ExitStatus
                                    Return New CommandResult With {
                                        .ExitCode = If(exitObj Is Nothing, -1, CInt(exitObj)),
                                        .Output = If(cmd.Result, ""),
                                        .Error = If(cmd.Error, "")}
                                End Using
                            Catch ex As Exception When TypeOf ex Is SshConnectionException OrElse
                                                       TypeOf ex Is System.Net.Sockets.SocketException OrElse
                                                       TypeOf ex Is SshOperationTimeoutException OrElse
                                                       TypeOf ex Is ObjectDisposedException
                                ' Drop the broken connection; the next call reconnects.
                                DropClient()
                                Throw
                            Finally
                                _lock.Release()
                            End Try
                        End Function, ct)
    End Function

    Private Sub EnsureConnected()
        If IsConnected Then Return
        DropClient()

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

        Dim info As New ConnectionInfo(_profile.Host.Trim(), _profile.Port, _profile.User, methods.ToArray()) With {
            .Timeout = TimeSpan.FromSeconds(10)
        }
        Dim c As New SshClient(info) With {.KeepAliveInterval = TimeSpan.FromSeconds(30)}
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
        _client = c
    End Sub

    Private Sub OnHostKey(sender As Object, e As HostKeyEventArgs)
        Dim fp = e.FingerPrintSHA256
        Dim saved = _profile.HostKeySha256
        If String.IsNullOrEmpty(saved) Then
            If _trust IsNot Nothing AndAlso _trust(fp) Then
                _profile.HostKeySha256 = fp
                NewlyTrustedFingerprint = fp
                e.CanTrust = True
            Else
                _hostKeyError = New OperationCanceledException("Η σύνδεση ακυρώθηκε: δεν εμπιστευτήκατε το κλειδί του server.")
                e.CanTrust = False
            End If
        ElseIf String.Equals(saved, fp, StringComparison.Ordinal) Then
            e.CanTrust = True
        Else
            _hostKeyError = New HostKeyChangedException(saved, fp)
            e.CanTrust = False
        End If
    End Sub

    Private Sub DropClient()
        Dim c = _client
        _client = Nothing
        If c Is Nothing Then Return
        Try
            If c.IsConnected Then c.Disconnect()
        Catch
        End Try
        c.Dispose()
    End Sub

    Public Sub Dispose() Implements IDisposable.Dispose
        ' The semaphore is not disposed: a running command may still release it.
        DropClient()
    End Sub

End Class
