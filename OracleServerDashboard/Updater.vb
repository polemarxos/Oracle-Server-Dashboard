Option Strict On
Option Explicit On

Imports System.IO
Imports System.Net.Http
Imports System.Reflection
Imports System.Threading
Imports OracleServerDashboard.Core

''' <summary>
''' Self-update from GitHub Releases. The new exe is accepted only if its SHA-256 matches SHA256SUMS.txt
''' of the release, and, once a public key is set below, only if SHA256SUMS.txt is signed with that key.
''' Nothing is written to disk unless the user chooses to update.
''' </summary>
Public Module Updater

    ''' <summary>
    ''' Public key (PEM) that release checksums must be signed with. Empty = SHA-256 check only.
    ''' Make a key pair with: dotnet run scripts/NewSigningKey.cs  (see README, "Υπογραφή ενημερώσεων").
    ''' </summary>
    Public Const UpdateSigningKey As String = ""

    Public ReadOnly Property CurrentVersion As Version
        Get
            Return GetType(Updater).Assembly.GetName().Version
        End Get
    End Property

    ''' <summary>"fd" (needs .NET runtime) or "standalone"; set when the release is built.</summary>
    Public ReadOnly Property Edition As String
        Get
            Dim a = GetType(Updater).Assembly.GetCustomAttributes(Of AssemblyMetadataAttribute)().
                    FirstOrDefault(Function(m) m.Key = "Edition")
            Return If(a?.Value = UpdateInfo.EditionStandalone, UpdateInfo.EditionStandalone, UpdateInfo.EditionFramework)
        End Get
    End Property

    Private Function NewHttp() As HttpClient
        Dim h As New HttpClient() With {.Timeout = TimeSpan.FromMinutes(10)}
        h.DefaultRequestHeaders.UserAgent.ParseAdd("OracleServerDashboard/" & CurrentVersion.ToString(3))
        Return h
    End Function

    ''' <summary>The latest release if it is newer than this copy, otherwise Nothing.</summary>
    Public Async Function CheckAsync(ct As CancellationToken) As Task(Of ReleaseInfo)
        Using http = NewHttp()
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json")
            Dim json = Await http.GetStringAsync(UpdateInfo.LatestApi, ct)
            Dim r = UpdateInfo.ParseRelease(json)
            If r Is Nothing OrElse Not UpdateInfo.IsNewer(CurrentVersion, r.Tag) Then Return Nothing
            If Not r.Assets.ContainsKey(UpdateInfo.AssetNameFor(Edition)) OrElse Not r.Assets.ContainsKey(UpdateInfo.SumsName) Then Return Nothing
            Return r
        End Using
    End Function

    ''' <summary>
    ''' Downloads and checks the new exe, then puts it in place of the running one
    ''' (the running exe is renamed to .old, which Windows allows). Returns the exe path to start.
    ''' </summary>
    Public Async Function DownloadAndInstallAsync(r As ReleaseInfo, progress As IProgress(Of (Done As Long, Total As Long)), ct As CancellationToken) As Task(Of String)
        Dim exe = Environment.ProcessPath
        If String.IsNullOrEmpty(exe) Then Throw New InvalidOperationException("Δεν βρέθηκε το αρχείο της εφαρμογής.")
        Dim assetName = UpdateInfo.AssetNameFor(Edition)

        Using http = NewHttp()
            ' 1. Checksums (and their signature, if the app has a key)
            Dim sumsBytes = Await http.GetByteArrayAsync(r.Assets(UpdateInfo.SumsName), ct)
            If UpdateSigningKey.Length > 0 Then
                Dim sigUrl As String = Nothing
                If Not r.Assets.TryGetValue(UpdateInfo.SigName, sigUrl) Then Throw New InvalidOperationException("Η έκδοση δεν είναι υπογεγραμμένη. Η ενημέρωση σταμάτησε.")
                Dim sig = Await http.GetByteArrayAsync(sigUrl, ct)
                If Not UpdateInfo.VerifySignature(sumsBytes, sig, UpdateSigningKey) Then Throw New InvalidOperationException("Η υπογραφή της έκδοσης δεν είναι έγκυρη. Η ενημέρωση σταμάτησε.")
            End If
            Dim expected As String = Nothing
            If Not UpdateInfo.ParseSums(System.Text.Encoding.UTF8.GetString(sumsBytes)).TryGetValue(assetName, expected) Then
                Throw New InvalidOperationException("Το " & UpdateInfo.SumsName & " δεν έχει το " & assetName & ".")
            End If

            ' 2. The exe, next to the current one
            Dim newPath = exe & ".new"
            Try
                Using resp = Await http.GetAsync(r.Assets(assetName), HttpCompletionOption.ResponseHeadersRead, ct)
                    resp.EnsureSuccessStatusCode()
                    Dim total = If(resp.Content.Headers.ContentLength, 0L)
                    Using src = Await resp.Content.ReadAsStreamAsync(ct), dst = File.Create(newPath)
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
                Dim actual As String
                Using fs = File.OpenRead(newPath)
                    actual = Convert.ToHexString(Security.Cryptography.SHA256.HashData(fs)).ToLowerInvariant()
                End Using
                If actual <> expected Then Throw New Security.Cryptography.CryptographicException("Το αρχείο που κατέβηκε δεν ταιριάζει με το SHA-256 της έκδοσης. Η ενημέρωση σταμάτησε.")
            Catch
                TryDelete(newPath)
                Throw
            End Try

            ' 3. Swap: current → .old, new → current. Undo if the second step fails.
            Dim oldPath = exe & ".old"
            TryDelete(oldPath)
            File.Move(exe, oldPath)
            Try
                File.Move(newPath, exe)
            Catch
                File.Move(oldPath, exe)
                TryDelete(newPath)
                Throw
            End Try
            Return exe
        End Using
    End Function

    ''' <summary>Starts the updated exe; it waits for this process to close before it opens.</summary>
    Public Sub StartUpdated(exe As String)
        Dim psi As New ProcessStartInfo(exe) With {.UseShellExecute = False}
        psi.ArgumentList.Add("--after-update")
        psi.ArgumentList.Add(Environment.ProcessId.ToString())
        Process.Start(psi)?.Dispose()
    End Sub

    ''' <summary>Called at start: waits for the old copy to exit (after an update) and removes the .old file.</summary>
    Public Sub AfterStart(args As String())
        If args.Length >= 2 AndAlso args(0) = "--after-update" Then
            Dim pid As Integer
            If Integer.TryParse(args(1), pid) Then
                Try
                    Using old = Process.GetProcessById(pid)
                        old.WaitForExit(20000)
                    End Using
                Catch ex As ArgumentException
                    ' already gone
                End Try
            End If
        End If
        Dim exe = Environment.ProcessPath
        If Not String.IsNullOrEmpty(exe) Then
            Dim oldPath = exe & ".old"
            For i = 1 To 5
                If Not File.Exists(oldPath) OrElse TryDelete(oldPath) Then Exit For
                Thread.Sleep(400)
            Next
        End If
    End Sub

    Private Function TryDelete(path As String) As Boolean
        Try
            If File.Exists(path) Then File.Delete(path)
            Return True
        Catch
            Return False
        End Try
    End Function

End Module

''' <summary>Shows what's new and installs the update with a progress bar.</summary>
Public Class UpdateForm
    Inherits DialogBase

    Private ReadOnly _release As ReleaseInfo
    Private ReadOnly bar As New ProgressBar() With {.Width = 460, .Height = 14, .Visible = False, .Margin = New Padding(0, 6, 0, 2)}
    Private ReadOnly lblProgress As Label
    Private _cts As CancellationTokenSource
    Public Property InstalledExe As String

    Public Sub New(r As ReleaseInfo)
        MyBase.New("Νέα έκδοση", "Ενημέρωση τώρα")
        _release = r
        Dim head = AddLabel($"Υπάρχει νέα έκδοση: {r.Version.ToString(3)}  (έχετε την {Updater.CurrentVersion.ToString(3)})")
        head.Font = Theme.UiFontBold
        AddLabel("Τι αλλάζει:", True)
        Dim notes As New TextBox() With {
            .Multiline = True, .ReadOnly = True, .ScrollBars = ScrollBars.Vertical, .Width = 460, .Height = 170,
            .BorderStyle = BorderStyle.FixedSingle, .BackColor = Theme.Back, .Margin = New Padding(0, 0, 0, 6),
            .Text = UpdateInfo.CleanNotes(r.Notes).Replace("**", "").Replace(vbLf, vbCrLf)}
        Content.Controls.Add(notes)
        AddLabel(If(Updater.UpdateSigningKey.Length > 0,
                    "Η ενημέρωση ελέγχεται με υπογραφή και SHA-256 πριν εγκατασταθεί.",
                    "Η ενημέρωση ελέγχεται με SHA-256 πριν εγκατασταθεί."), True)
        Content.Controls.Add(bar)
        lblProgress = AddLabel("", True)
        CancelBtn.Text = "Αργότερα"
        AddButtons()
    End Sub

    Protected Overrides Function ValidateAndApply() As Boolean
        If _cts Is Nothing Then Dim ignored = InstallAsync()
        Return False ' the dialog closes itself when the install finishes
    End Function

    Private Async Function InstallAsync() As Task
        _cts = New CancellationTokenSource()
        OkButton.Enabled = False
        CancelBtn.Text = "Ακύρωση"
        bar.Visible = True
        Dim p As New Progress(Of (Done As Long, Total As Long))(
            Sub(x)
                If x.Total > 0 Then bar.Value = CInt(Math.Min(100, x.Done * 100L \ x.Total))
                lblProgress.Text = "Λήψη " & Fmt.Bytes(x.Done) & If(x.Total > 0, " από " & Fmt.Bytes(x.Total), "")
            End Sub)
        Try
            InstalledExe = Await Updater.DownloadAndInstallAsync(_release, p, _cts.Token)
            DialogResult = DialogResult.OK
            Close()
        Catch ex As OperationCanceledException
            If IsDisposed Then Return
            DialogResult = DialogResult.Cancel
            Close()
        Catch ex As Exception
            If IsDisposed Then Return
            Dim msg = ex.Message
            If TypeOf ex Is UnauthorizedAccessException Then msg = "Δεν επιτρέπεται εγγραφή στον φάκελο της εφαρμογής. Μετακινήστε την εφαρμογή σε φάκελο σας (π.χ. Έγγραφα) ή κατεβάστε τη νέα έκδοση χειροκίνητα."
            MessageBox.Show(Me, "Η ενημέρωση δεν έγινε: " & msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
            bar.Visible = False
            lblProgress.Text = ""
            OkButton.Enabled = True
            CancelBtn.Text = "Αργότερα"
            _cts.Dispose()
            _cts = Nothing
        End Try
    End Function

    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        If _cts IsNot Nothing AndAlso DialogResult <> DialogResult.OK Then _cts.Cancel()
        MyBase.OnFormClosing(e)
    End Sub

End Class
