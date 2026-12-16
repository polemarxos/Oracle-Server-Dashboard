Option Strict On
Option Explicit On

Imports System.IO
Imports System.IO.Compression
Imports System.Net.Http
Imports System.Runtime.InteropServices
Imports System.Security.Cryptography
Imports System.Threading
Imports OracleServerDashboard.Core

''' <summary>
''' Tools the app needs live in the "tools" folder next to OracleServerDashboard.exe.
''' Tools that are part of Windows (Remote Desktop, Windows Terminal) are used where Windows keeps them.
''' </summary>
Public Module Tools

    Public ReadOnly Property AppDir As String
        Get
            Return AppContext.BaseDirectory
        End Get
    End Property

    ''' <summary>ssh.exe: the copy in tools\OpenSSH first, then the one built into Windows. Nothing if neither exists.</summary>
    Public Function FindSsh() As String
        Dim own = Path.Combine(ToolsCatalog.OpenSshDir(AppDir), "ssh.exe")
        If File.Exists(own) Then Return own
        Dim windows = Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe")
        If File.Exists(windows) Then Return windows
        Return Nothing
    End Function

    ''' <summary>
    ''' Downloads Win32-OpenSSH (Microsoft's build, from GitHub) into tools\OpenSSH.
    ''' The file is checked against the SHA-256 GitHub publishes before anything is unpacked.
    ''' </summary>
    Public Async Function DownloadOpenSshAsync(progress As IProgress(Of (Done As Long, Total As Long)), ct As CancellationToken) As Task(Of String)
        Dim target = ToolsCatalog.OpenSshDir(AppDir)
        Directory.CreateDirectory(ToolsCatalog.ToolsDir(AppDir)) ' fails early if the app folder is read-only

        Using http As New HttpClient() With {.Timeout = TimeSpan.FromMinutes(5)}
            http.DefaultRequestHeaders.UserAgent.ParseAdd("OracleServerDashboard")
            Dim json = Await http.GetStringAsync(ToolsCatalog.OpenSshReleaseApi, ct)
            Dim asset = ToolsCatalog.FindAsset(json, ToolsCatalog.OpenSshAssetName(RuntimeInformation.OSArchitecture))
            If asset Is Nothing Then Throw New InvalidOperationException("Δεν βρέθηκε έγκυρο αρχείο OpenSSH με checksum στο GitHub.")

            Dim tmpZip = Path.Combine(ToolsCatalog.ToolsDir(AppDir), "OpenSSH.download")
            Try
                Using resp = Await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, ct)
                    resp.EnsureSuccessStatusCode()
                    Dim total = If(resp.Content.Headers.ContentLength, asset.Size)
                    Using src = Await resp.Content.ReadAsStreamAsync(ct), dst = File.Create(tmpZip)
                        Dim buf(81919) As Byte
                        Dim done As Long = 0
                        Do
                            Dim n = Await src.ReadAsync(buf, ct)
                            If n = 0 Then Exit Do
                            Await dst.WriteAsync(buf.AsMemory(0, n), ct)
                            done += n
                            progress?.Report((done, total))
                        Loop
                    End Using
                End Using

                Dim hash As String
                Using fs = File.OpenRead(tmpZip)
                    hash = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant()
                End Using
                If hash <> asset.Sha256 Then Throw New CryptographicException("Το αρχείο που κατέβηκε δεν ταιριάζει με το checksum του GitHub. Δεν εγκαταστάθηκε.")

                ' Unpack into a new folder, then swap it in, so a failed unpack never leaves half a tool.
                Dim staging = target & ".new"
                If Directory.Exists(staging) Then Directory.Delete(staging, True)
                Directory.CreateDirectory(staging)
                Using zip = ZipFile.OpenRead(tmpZip)
                    For Each entry In zip.Entries
                        Dim rel = ToolsCatalog.ExtractTarget(entry.FullName)
                        If rel Is Nothing Then Continue For
                        Dim dest = Path.GetFullPath(Path.Combine(staging, rel))
                        If Not dest.StartsWith(Path.GetFullPath(staging) & Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) Then Continue For
                        If entry.FullName.EndsWith("/"c) OrElse entry.FullName.EndsWith("\"c) Then
                            Directory.CreateDirectory(dest)
                        Else
                            Directory.CreateDirectory(Path.GetDirectoryName(dest))
                            entry.ExtractToFile(dest, True)
                        End If
                    Next
                End Using
                If Not File.Exists(Path.Combine(staging, "ssh.exe")) Then
                    Directory.Delete(staging, True)
                    Throw New InvalidOperationException("Το πακέτο OpenSSH δεν περιείχε ssh.exe.")
                End If
                If Directory.Exists(target) Then Directory.Delete(target, True)
                Directory.Move(staging, target)
                Return Path.Combine(target, "ssh.exe")
            Finally
                Try
                    If File.Exists(tmpZip) Then File.Delete(tmpZip)
                Catch
                End Try
            End Try
        End Using
    End Function

End Module

''' <summary>Small window with a progress bar while a tool downloads.</summary>
Public Class ToolDownloadForm
    Inherits DialogBase

    Private ReadOnly bar As New ProgressBar() With {.Width = 420, .Height = 16, .Margin = New Padding(0, 4, 0, 4)}
    Private ReadOnly lbl As Label
    Private ReadOnly _cts As New CancellationTokenSource()
    Public Property ResultPath As String
    Public Property [Error] As Exception

    Public Sub New()
        MyBase.New("Λήψη OpenSSH", "OK")
        AddLabel("Λήψη του OpenSSH της Microsoft στον φάκελο «tools» δίπλα στην εφαρμογή…")
        Content.Controls.Add(bar)
        lbl = AddLabel("", True)
        OkButton.Visible = False
        AddButtons()
        AddHandler CancelBtn.Click, Sub() _cts.Cancel()
        AddHandler Shown, Async Sub() Await RunAsync()
    End Sub

    Private Async Function RunAsync() As Task
        Dim p As New Progress(Of (Done As Long, Total As Long))(
            Sub(x)
                If x.Total > 0 Then bar.Value = CInt(Math.Min(100, x.Done * 100L \ x.Total))
                lbl.Text = $"{Fmt.Bytes(x.Done)} από {Fmt.Bytes(x.Total)}"
            End Sub)
        Try
            ResultPath = Await Tools.DownloadOpenSshAsync(p, _cts.Token)
            DialogResult = DialogResult.OK
        Catch ex As OperationCanceledException
            DialogResult = DialogResult.Cancel
        Catch ex As Exception
            [Error] = ex
            DialogResult = DialogResult.Abort
        End Try
        Close()
    End Function

    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        _cts.Cancel()
        MyBase.OnFormClosing(e)
    End Sub

End Class
