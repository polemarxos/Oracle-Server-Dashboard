Option Strict On
Option Explicit On

Imports System.IO
Imports System.Threading
Imports Renci.SshNet
Imports Renci.SshNet.Common
Imports Renci.SshNet.Sftp
Imports OracleServerDashboard.Core

''' <summary>Browse the server's disk like Explorer; upload (button or drag &amp; drop), download, rename, delete.</summary>
Public Class FilesPage
    Inherits PageBase

    Private _path As String = ""
    Private _home As String = ""
    Private ReadOnly _back As New Stack(Of String)
    Private _busy As Boolean
    Private _transferCts As CancellationTokenSource

    Private ReadOnly btnBack As Button = IconOnly(IcoBack, "Πίσω")
    Private ReadOnly btnUp As Button = IconOnly(IcoUp, "Επάνω φάκελος")
    Private ReadOnly btnHome As Button = IconOnly(IcoHome, "Αρχικός φάκελος")
    Private ReadOnly btnRefresh As Button = IconOnly(IcoRefresh, "Ανανέωση")
    Private ReadOnly txtPath As New TextBox() With {.BorderStyle = BorderStyle.FixedSingle, .Width = 380, .Margin = New Padding(6, 3, 10, 0), .Font = Theme.UiFont}
    Private ReadOnly chkHidden As New CheckBox() With {.Text = "Κρυφά", .AutoSize = True, .Margin = New Padding(0, 5, 10, 0), .BackColor = Theme.Surface}
    Private ReadOnly btnUpload As Button = MakeButton("Ανέβασμα", ButtonKind.Primary, IcoUpload)
    Private ReadOnly btnDownload As Button = MakeButton("Λήψη", ButtonKind.Secondary, IcoDownload)
    Private ReadOnly btnNewFolder As Button = MakeButton("Νέος φάκελος", ButtonKind.Secondary, IcoNewFolder)
    Private ReadOnly btnRename As Button = MakeButton("Μετονομασία", ButtonKind.Secondary, IcoRename)
    Private ReadOnly btnDelete As Button = MakeButton("Διαγραφή", ButtonKind.Danger, IcoDelete)
    Private ReadOnly lv As New ListView()
    Private ReadOnly icons As New ImageList() With {.ColorDepth = ColorDepth.Depth32Bit, .ImageSize = New Size(16, 16)}
    Private ReadOnly lblStatus As New Label() With {.AutoSize = True, .ForeColor = Theme.Muted, .Margin = New Padding(0, 6, 12, 0), .BackColor = Theme.Surface}
    Private ReadOnly progress As New ProgressBar() With {.Width = 220, .Height = 14, .Visible = False, .Margin = New Padding(0, 7, 8, 0)}
    Private ReadOnly btnCancel As Button = MakeButton("Ακύρωση", ButtonKind.Ghost)
    Private _sortColumn As Integer

    Public Sub New(host As IHost)
        MyBase.New(host, "Αρχεία", "Ο δίσκος του server. Σύρετε αρχεία ή φακέλους από τα Windows εδώ για ανέβασμα.")

        Dim left As FlowLayoutPanel = Nothing, right As FlowLayoutPanel = Nothing
        Dim bar = Toolbar(left, right)
        left.Controls.AddRange({btnBack, btnUp, btnHome, btnRefresh, txtPath, chkHidden})
        right.Controls.AddRange({btnUpload, btnDownload, btnNewFolder, btnRename, btnDelete})
        btnDelete.Margin = Padding.Empty

        icons.Images.Add("dir", GlyphImage(IcoFolder, Color.FromArgb(214, 158, 46)))
        icons.Images.Add("file", GlyphImage(IcoFile, Theme.Muted))
        icons.Images.Add("link", GlyphImage(IcoFile, Theme.Accent))
        Theme.StyleList(lv)
        lv.Dock = DockStyle.Fill
        lv.SmallImageList = icons
        lv.AllowDrop = True
        lv.Columns.Add("Όνομα", 340)
        lv.Columns.Add("Μέγεθος", 100, HorizontalAlignment.Right)
        lv.Columns.Add("Τροποποίηση", 140)
        lv.Columns.Add("Δικαιώματα", 100)

        Dim footer As New FlowLayoutPanel() With {.Dock = DockStyle.Bottom, .AutoSize = True, .WrapContents = False, .BackColor = Theme.Surface, .Padding = New Padding(0, 8, 0, 0)}
        btnCancel.Visible = False
        footer.Controls.AddRange({lblStatus, progress, btnCancel})

        Dim card As New Card() With {.Dock = DockStyle.Fill}
        card.Controls.Add(lv)
        card.Controls.Add(footer)
        card.Controls.Add(bar)
        Body.Controls.Add(card)

        Dim menu As New ContextMenuStrip()
        menu.Items.Add("Άνοιγμα", Nothing, Async Sub() Await OpenSelectedAsync())
        menu.Items.Add("Λήψη…", Nothing, Async Sub() Await DownloadAsync())
        menu.Items.Add("Μετονομασία", Nothing, Async Sub() Await RenameAsync())
        menu.Items.Add("Αντιγραφή διαδρομής", Nothing, Sub()
                                                          Dim it = SelectedEntries().FirstOrDefault()
                                                          If it IsNot Nothing Then Clipboard.SetText(it.FullName)
                                                      End Sub)
        menu.Items.Add(New ToolStripSeparator())
        menu.Items.Add("Διαγραφή", Nothing, Async Sub() Await DeleteAsync())
        lv.ContextMenuStrip = menu

        AddHandler btnBack.Click, Async Sub()
                                      If _back.Count > 0 Then Await NavigateAsync(_back.Pop(), False)
                                  End Sub
        AddHandler btnUp.Click, Async Sub() Await NavigateAsync(RemotePath.Parent(_path))
        AddHandler btnHome.Click, Async Sub() Await NavigateAsync(_home)
        AddHandler btnRefresh.Click, Async Sub() Await NavigateAsync(_path, False)
        AddHandler chkHidden.CheckedChanged, Async Sub() Await NavigateAsync(_path, False)
        AddHandler txtPath.KeyDown, Async Sub(s, e)
                                        If e.KeyCode = Keys.Enter Then
                                            e.SuppressKeyPress = True
                                            Await NavigateAsync(txtPath.Text.Trim())
                                        End If
                                    End Sub
        AddHandler btnUpload.Click, Async Sub() Await UploadPickAsync()
        AddHandler btnDownload.Click, Async Sub() Await DownloadAsync()
        AddHandler btnNewFolder.Click, Async Sub() Await NewFolderAsync()
        AddHandler btnRename.Click, Async Sub() Await RenameAsync()
        AddHandler btnDelete.Click, Async Sub() Await DeleteAsync()
        AddHandler btnCancel.Click, Sub() _transferCts?.Cancel()
        AddHandler lv.DoubleClick, Async Sub() Await OpenSelectedAsync()
        AddHandler lv.SelectedIndexChanged, Sub() UpdateUi()
        AddHandler lv.ColumnClick, Sub(s, e)
                                       _sortColumn = e.Column
                                       SortItems()
                                   End Sub
        AddHandler lv.KeyDown, Async Sub(s, e)
                                   Select Case e.KeyCode
                                       Case Keys.Delete : Await DeleteAsync()
                                       Case Keys.F2 : Await RenameAsync()
                                       Case Keys.F5 : Await NavigateAsync(_path, False)
                                       Case Keys.Back : Await NavigateAsync(RemotePath.Parent(_path))
                                       Case Keys.Enter : Await OpenSelectedAsync()
                                   End Select
                               End Sub
        AddHandler lv.DragEnter, Sub(s, e) e.Effect = If(CanDrop(e), DragDropEffects.Copy, DragDropEffects.None)
        AddHandler lv.DragOver, Sub(s, e) e.Effect = If(CanDrop(e), DragDropEffects.Copy, DragDropEffects.None)
        AddHandler lv.DragDrop, Async Sub(s, e)
                                    Dim files = TryCast(e.Data.GetData(DataFormats.FileDrop), String())
                                    If files IsNot Nothing Then Await UploadAsync(files)
                                End Sub
        UpdateUi()
    End Sub

    Private Shared Function IconOnly(glyph As String, tip As String) As Button
        Dim b = MakeButton("", ButtonKind.Ghost, glyph)
        b.Padding = New Padding(4, 3, 4, 3)
        b.Margin = New Padding(0, 0, 2, 0)
        b.AccessibleName = tip
        Dim t As New ToolTip()
        t.SetToolTip(b, tip)
        Return b
    End Function

    Private Function CanDrop(e As DragEventArgs) As Boolean
        Return Connected() AndAlso Not _busy AndAlso _path.Length > 0 AndAlso e.Data.GetDataPresent(DataFormats.FileDrop)
    End Function

    Public Overrides Sub OnConnectionChanged()
        _transferCts?.Cancel()
        _path = "" : _home = ""
        _back.Clear()
        lv.Items.Clear()
        txtPath.Text = ""
        lblStatus.Text = If(Connected(), "", "Δεν υπάρχει σύνδεση.")
        UpdateUi()
    End Sub

    Public Overrides Async Sub OnShown()
        If Connected() AndAlso _path.Length = 0 Then Await NavigateAsync("")
    End Sub

    Private Sub UpdateUi()
        Dim ok = Connected() AndAlso Not _busy
        Dim sel = lv.SelectedItems.Count
        For Each b In {btnUp, btnHome, btnRefresh, btnUpload, btnNewFolder}
            b.Enabled = ok AndAlso _path.Length > 0
        Next
        btnBack.Enabled = ok AndAlso _back.Count > 0
        btnDownload.Enabled = ok AndAlso sel > 0
        btnDelete.Enabled = ok AndAlso sel > 0
        btnRename.Enabled = ok AndAlso sel = 1
        txtPath.Enabled = ok
        chkHidden.Enabled = ok
    End Sub

    Private Function SelectedEntries() As List(Of ISftpFile)
        Return lv.SelectedItems.Cast(Of ListViewItem)().Select(Function(i) DirectCast(i.Tag, ISftpFile)).ToList()
    End Function

    Private Function SftpAsync() As Task(Of SftpClient)
        Dim session = Host.Session
        If session Is Nothing Then Throw New InvalidOperationException("Δεν υπάρχει σύνδεση.")
        Return Task.Run(Function() session.GetSftp())
    End Function

    ' ---------------- browsing ----------------

    Private Async Function NavigateAsync(path As String, Optional remember As Boolean = True) As Task
        If Not Connected() OrElse _busy Then Return
        _busy = True : UpdateUi()
        lblStatus.Text = "Φόρτωση…"
        Try
            Dim sftp = Await SftpAsync()
            If _home.Length = 0 Then _home = sftp.WorkingDirectory
            Dim target = If(String.IsNullOrEmpty(path), _home, path)
            If target.StartsWith("~", StringComparison.Ordinal) Then target = _home & target.Substring(1)
            Dim showHidden = chkHidden.Checked
            Dim result = Await Task.Run(Function()
                                            Dim full = sftp.GetAttributes(target)
                                            If Not full.IsDirectory Then Throw New SftpPathNotFoundException("Δεν είναι φάκελος: " & target)
                                            Dim entries = sftp.ListDirectory(target).Where(Function(f) f.Name <> "." AndAlso f.Name <> ".." AndAlso (showHidden OrElse Not f.Name.StartsWith("."c))).ToList()
                                            Dim free As String = ""
                                            Try
                                                Dim st = sftp.GetStatus(target)
                                                free = $"ελεύθερα {Fmt.Bytes(CDbl(st.AvailableBlocks) * st.FileSystemBlockSize)} από {Fmt.Bytes(CDbl(st.TotalBlocks) * st.FileSystemBlockSize)}"
                                            Catch
                                            End Try
                                            Return (entries, free)
                                        End Function)
            If remember AndAlso _path.Length > 0 AndAlso _path <> target Then _back.Push(_path)
            _path = target.TrimEnd("/"c)
            If _path.Length = 0 Then _path = "/"
            txtPath.Text = _path
            Fill(result.entries)
            Dim nDirs = result.entries.Where(Function(f) f.IsDirectory).Count()
            lblStatus.Text = $"{nDirs} φάκελοι, {result.entries.Count - nDirs} αρχεία" & If(result.free.Length > 0, "   ·   " & result.free, "")
        Catch ex As Exception
            lblStatus.Text = ""
            txtPath.Text = _path
            ShowWarning(FileError(ex))
            If TypeOf ex Is SshConnectionException Then Host.Session?.ResetSftp()
        Finally
            _busy = False
            UpdateUi()
        End Try
    End Function

    Private Sub Fill(entries As List(Of ISftpFile))
        lv.BeginUpdate()
        lv.Items.Clear()
        For Each f In entries
            Dim it As New ListViewItem(f.Name) With {.Tag = f, .ImageKey = If(f.IsDirectory, "dir", If(f.IsSymbolicLink, "link", "file"))}
            it.SubItems.Add(If(f.IsDirectory, "", Fmt.Bytes(f.Length)))
            it.SubItems.Add(f.LastWriteTime.ToString("dd/MM/yyyy HH:mm"))
            it.SubItems.Add(Perms(f))
            If f.Name.StartsWith("."c) Then it.ForeColor = Theme.Muted
            lv.Items.Add(it)
        Next
        SortItems()
        lv.EndUpdate()
    End Sub

    Private Sub SortItems()
        Dim col = _sortColumn
        Dim items = lv.Items.Cast(Of ListViewItem)().ToList()
        Dim sorted = items.OrderByDescending(Function(i) DirectCast(i.Tag, ISftpFile).IsDirectory)
        Select Case col
            Case 1 : sorted = sorted.ThenByDescending(Function(i) DirectCast(i.Tag, ISftpFile).Length)
            Case 2 : sorted = sorted.ThenByDescending(Function(i) DirectCast(i.Tag, ISftpFile).LastWriteTime)
            Case Else : sorted = sorted.ThenBy(Function(i) i.Text, StringComparer.CurrentCultureIgnoreCase)
        End Select
        Dim list = sorted.ToList()
        lv.BeginUpdate()
        lv.Items.Clear()
        lv.Items.AddRange(list.ToArray())
        lv.EndUpdate()
    End Sub

    Private Shared Function Perms(f As ISftpFile) As String
        Dim c = Function(b As Boolean, ch As Char) If(b, ch, "-"c)
        Return New String({If(f.IsDirectory, "d"c, If(f.IsSymbolicLink, "l"c, "-"c)),
                           c(f.OwnerCanRead, "r"c), c(f.OwnerCanWrite, "w"c), c(f.OwnerCanExecute, "x"c),
                           c(f.GroupCanRead, "r"c), c(f.GroupCanWrite, "w"c), c(f.GroupCanExecute, "x"c),
                           c(f.OthersCanRead, "r"c), c(f.OthersCanWrite, "w"c), c(f.OthersCanExecute, "x"c)})
    End Function

    Private Async Function OpenSelectedAsync() As Task
        Dim sel = SelectedEntries()
        If sel.Count <> 1 Then Return
        If sel(0).IsDirectory OrElse (sel(0).IsSymbolicLink AndAlso Await IsDirAsync(sel(0).FullName)) Then
            Await NavigateAsync(sel(0).FullName)
        Else
            Await DownloadAsync()
        End If
    End Function

    Private Async Function IsDirAsync(path As String) As Task(Of Boolean)
        Try
            Dim sftp = Await SftpAsync()
            Return Await Task.Run(Function() sftp.GetAttributes(path).IsDirectory)
        Catch
            Return False
        End Try
    End Function

    ' ---------------- changes ----------------

    Private Async Function NewFolderAsync() As Task
        Dim name = InputDialog.Ask(FindForm(), "Νέος φάκελος", "Όνομα φακέλου:", "Νέος φάκελος")
        If name Is Nothing Then Return
        name = name.Trim()
        If Not RemotePath.IsValidName(name) Then
            ShowWarning("Μη έγκυρο όνομα.") : Return
        End If
        Await DoAsync(Sub(sftp) sftp.CreateDirectory(RemotePath.Join(_path, name)))
    End Function

    Private Async Function RenameAsync() As Task
        Dim sel = SelectedEntries()
        If sel.Count <> 1 Then Return
        Dim name = InputDialog.Ask(FindForm(), "Μετονομασία", "Νέο όνομα:", sel(0).Name)
        If name Is Nothing OrElse name.Trim() = sel(0).Name Then Return
        name = name.Trim()
        If Not RemotePath.IsValidName(name) Then
            ShowWarning("Μη έγκυρο όνομα.") : Return
        End If
        Dim src = sel(0).FullName
        Await DoAsync(Sub(sftp) sftp.RenameFile(src, RemotePath.Join(_path, name)))
    End Function

    Private Async Function DeleteAsync() As Task
        Dim sel = SelectedEntries()
        If sel.Count = 0 OrElse Not Connected() Then Return
        Dim what = If(sel.Count = 1, $"«{sel(0).Name}»", $"{sel.Count} στοιχεία")
        Dim hasDir = sel.Any(Function(f) f.IsDirectory)
        If Not Confirm($"Οριστική διαγραφή του {what} από τον server;" & If(hasDir, Environment.NewLine & "Οι φάκελοι διαγράφονται μαζί με όλο το περιεχόμενό τους.", "") &
                       Environment.NewLine & "Δεν υπάρχει κάδος ανακύκλωσης στον server.", True) Then Return
        _busy = True : UpdateUi()
        Try
            Dim cmd = "rm -rf -- " & String.Join(" ", sel.Select(Function(f) Services.Quote(f.FullName))) & " 2>&1"
            Dim res = Await Host.Session.RunAsync(cmd, TimeSpan.FromMinutes(5), Host.Token)
            If res.ExitCode <> 0 Then
                Dim msg = (res.Output & res.Error).Trim()
                If msg.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) Then msg = "Δεν έχετε δικαίωμα να διαγράψετε κάποια από αυτά." & Environment.NewLine & msg
                ShowWarning(msg)
            End If
        Catch ex As Exception When Not TypeOf ex Is OperationCanceledException
            ShowWarning(Host.Friendly(ex))
        Finally
            _busy = False
        End Try
        Await NavigateAsync(_path, False)
    End Function

    Private Async Function DoAsync(action As Action(Of SftpClient)) As Task
        _busy = True : UpdateUi()
        Try
            Dim sftp = Await SftpAsync()
            Await Task.Run(Sub() action(sftp))
        Catch ex As Exception
            ShowWarning(FileError(ex))
        Finally
            _busy = False
        End Try
        Await NavigateAsync(_path, False)
    End Function

    ' ---------------- transfers ----------------

    Private Async Function UploadPickAsync() As Task
        Using d As New OpenFileDialog() With {.Multiselect = True, .Title = "Ανέβασμα στο " & _path}
            If d.ShowDialog(FindForm()) <> DialogResult.OK Then Return
            Await UploadAsync(d.FileNames)
        End Using
    End Function

    Private Async Function UploadAsync(localPaths As String()) As Task
        If Not Connected() OrElse _busy OrElse _path.Length = 0 Then Return
        ' Build the list of files (folders are uploaded with everything inside).
        Dim jobs As New List(Of (Local As String, Remote As String))
        Dim dirs As New List(Of String)
        For Each lp In localPaths
            If Directory.Exists(lp) Then
                Dim baseRemote = RemotePath.Join(_path, Path.GetFileName(lp.TrimEnd("\"c)))
                dirs.Add(baseRemote)
                For Each d In Directory.EnumerateDirectories(lp, "*", SearchOption.AllDirectories)
                    dirs.Add(baseRemote & "/" & Path.GetRelativePath(lp, d).Replace("\"c, "/"c))
                Next
                For Each f In Directory.EnumerateFiles(lp, "*", SearchOption.AllDirectories)
                    jobs.Add((f, baseRemote & "/" & Path.GetRelativePath(lp, f).Replace("\"c, "/"c)))
                Next
            ElseIf File.Exists(lp) Then
                jobs.Add((lp, RemotePath.Join(_path, Path.GetFileName(lp))))
            End If
        Next
        If jobs.Count = 0 AndAlso dirs.Count = 0 Then Return

        Dim sftp As SftpClient
        Try
            sftp = Await SftpAsync()
        Catch ex As Exception
            ShowWarning(FileError(ex)) : Return
        End Try

        Dim existing = Await Task.Run(Function() jobs.Where(Function(j) sftp.Exists(j.Remote)).Count())
        If existing > 0 AndAlso Not Confirm($"{existing} αρχεία υπάρχουν ήδη στον server. Να αντικατασταθούν;", True) Then Return

        Dim total = Math.Max(1L, jobs.Sum(Function(j) New FileInfo(j.Local).Length))
        Await TransferAsync($"Ανέβασμα {jobs.Count} αρχείων", total,
            Async Function(ct, report)
                For Each d In dirs
                    If Not Await Task.Run(Function() sftp.Exists(d)) Then Await Task.Run(Sub() sftp.CreateDirectory(d))
                Next
                Dim done As Long = 0
                For Each j In jobs
                    ct.ThrowIfCancellationRequested()
                    Dim before = done
                    Using fs = File.OpenRead(j.Local)
                        Await sftp.UploadFileAsync(fs, j.Remote, True,
                            New Progress(Of UploadFileProgressReport)(Sub(p) report(before + CLng(p.TotalBytesUploaded), Path.GetFileName(j.Local))), ct)
                        done += fs.Length
                    End Using
                Next
            End Function)
        Await NavigateAsync(_path, False)
    End Function

    Private Async Function DownloadAsync() As Task
        Dim sel = SelectedEntries()
        If sel.Count = 0 OrElse Not Connected() OrElse _busy Then Return

        Dim targetDir As String
        Dim singleFileTarget As String = Nothing
        If sel.Count = 1 AndAlso Not sel(0).IsDirectory Then
            Using d As New SaveFileDialog() With {.FileName = sel(0).Name, .Title = "Λήψη αρχείου", .OverwritePrompt = True}
                If d.ShowDialog(FindForm()) <> DialogResult.OK Then Return
                singleFileTarget = d.FileName
                targetDir = Path.GetDirectoryName(d.FileName)
            End Using
        Else
            Using d As New FolderBrowserDialog() With {.Description = "Πού να αποθηκευτούν;", .UseDescriptionForTitle = True}
                If d.ShowDialog(FindForm()) <> DialogResult.OK Then Return
                targetDir = d.SelectedPath
            End Using
        End If

        Dim sftp As SftpClient
        Try
            sftp = Await SftpAsync()
        Catch ex As Exception
            ShowWarning(FileError(ex)) : Return
        End Try

        ' Expand folders into files (done on the server side listing).
        Dim jobs = Await Task.Run(Function()
                                      Dim list As New List(Of (Remote As ISftpFile, Local As String))
                                      For Each f In sel
                                          If f.IsDirectory Then
                                              CollectRemote(sftp, f.FullName, Path.Combine(targetDir, SafeLocalName(f.Name)), list)
                                          Else
                                              list.Add((f, If(singleFileTarget, Path.Combine(targetDir, SafeLocalName(f.Name)))))
                                          End If
                                      Next
                                      Return list
                                  End Function)
        Dim total = Math.Max(1L, jobs.Sum(Function(j) j.Remote.Length))
        Await TransferAsync($"Λήψη {jobs.Count} αρχείων", total,
            Async Function(ct, report)
                Dim done As Long = 0
                For Each j In jobs
                    ct.ThrowIfCancellationRequested()
                    Directory.CreateDirectory(Path.GetDirectoryName(j.Local))
                    Dim before = done
                    Dim tmp = j.Local & ".part"
                    Try
                        Using fs = File.Create(tmp)
                            Await sftp.DownloadFileAsync(j.Remote.FullName, fs,
                                New Progress(Of DownloadFileProgressReport)(Sub(p) report(before + CLng(p.TotalBytesDownloaded), j.Remote.Name)), ct)
                        End Using
                        File.Move(tmp, j.Local, True)
                    Catch
                        Try
                            File.Delete(tmp)
                        Catch
                        End Try
                        Throw
                    End Try
                    done += j.Remote.Length
                Next
            End Function)
        If singleFileTarget Is Nothing AndAlso Directory.Exists(targetDir) Then lblStatus.Text &= "   ·   αποθηκεύτηκαν στο " & targetDir
    End Function

    Private Shared Sub CollectRemote(sftp As SftpClient, remoteDir As String, localDir As String, list As List(Of (Remote As ISftpFile, Local As String)))
        For Each f In sftp.ListDirectory(remoteDir)
            If f.Name = "." OrElse f.Name = ".." Then Continue For
            If f.IsDirectory Then
                CollectRemote(sftp, f.FullName, Path.Combine(localDir, SafeLocalName(f.Name)), list)
            ElseIf f.IsRegularFile Then
                list.Add((f, Path.Combine(localDir, SafeLocalName(f.Name))))
            End If
        Next
    End Sub

    ''' <summary>Linux allows characters in names that Windows does not (: * ? " &lt; &gt; |).</summary>
    Private Shared Function SafeLocalName(name As String) As String
        Dim bad = Path.GetInvalidFileNameChars()
        Return New String(name.Select(Function(c) If(bad.Contains(c), "_"c, c)).ToArray())
    End Function

    ''' <summary>Runs a transfer with the progress bar and the Cancel button.</summary>
    Private Async Function TransferAsync(title As String, totalBytes As Long,
                                         work As Func(Of CancellationToken, Action(Of Long, String), Task)) As Task
        _busy = True : UpdateUi()
        Dim cts = CancellationTokenSource.CreateLinkedTokenSource(Host.Token)
        _transferCts = cts
        progress.Value = 0 : progress.Visible = True : btnCancel.Visible = True
        lblStatus.Text = title & "…"
        Dim started = DateTime.Now
        Dim report As Action(Of Long, String) =
            Sub(bytes, name)
                progress.Value = CInt(Math.Max(0, Math.Min(100, bytes * 100L \ totalBytes)))
                Dim secs = Math.Max(0.5, (DateTime.Now - started).TotalSeconds)
                lblStatus.Text = $"{title}: {name}  ·  {Fmt.Bytes(bytes)} από {Fmt.Bytes(totalBytes)}  ·  {Fmt.Bytes(bytes / secs)}/s"
            End Sub
        Try
            Await work(cts.Token, report)
            lblStatus.Text = title & ": ολοκληρώθηκε."
        Catch ex As OperationCanceledException
            lblStatus.Text = title & ": ακυρώθηκε."
        Catch ex As Exception
            lblStatus.Text = title & ": απέτυχε."
            ShowWarning(FileError(ex))
        Finally
            cts.Dispose()
            _transferCts = Nothing
            progress.Visible = False : btnCancel.Visible = False
            _busy = False
            UpdateUi()
        End Try
    End Function

    Private Function FileError(ex As Exception) As String
        Select Case True
            Case TypeOf ex Is SftpPermissionDeniedException
                Return "Δεν επιτρέπεται: ο χρήστης «" & Host.Profile?.User & "» δεν έχει δικαίωμα εδώ." & Environment.NewLine &
                       "Ανεβάστε το αρχείο στον αρχικό σας φάκελο και μετακινήστε το από τις Εντολές με sudo mv."
            Case TypeOf ex Is SftpPathNotFoundException
                Return "Δεν βρέθηκε: " & ex.Message
            Case TypeOf ex Is IOException
                Return "Σφάλμα αρχείου στα Windows: " & ex.Message
            Case Else
                Return Host.Friendly(ex)
        End Select
    End Function

End Class
