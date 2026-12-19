Option Strict On
Option Explicit On

Imports System.Threading
Imports Renci.SshNet.Common
Imports OracleServerDashboard.Core

Public Class MainForm
    Inherits Form
    Implements IHost, IAddonEnvironment

    ' ---- state ----
    Private ReadOnly _store As New ProfileStore(ProfileStore.DefaultPath())
    Private _profiles As List(Of ServerProfile)
    Private _session As SshSession
    Private _active As ServerProfile
    Private _prev As Snapshot
    Private _everSucceeded As Boolean
    Private _polling As Boolean
    Private _exiting As Boolean
    Private _trayHintShown As Boolean
    Private _cts As New CancellationTokenSource()
    Private _desktop As DesktopInfo
    Private ReadOnly _alerts As New AlertEvaluator()
    Private ReadOnly _showSignal As EventWaitHandle
    Private _showWait As RegisteredWaitHandle

    ' ---- header ----
    Private ReadOnly cboServer As New ComboBox() With {.DropDownStyle = ComboBoxStyle.DropDownList, .Width = 200, .FlatStyle = FlatStyle.Flat, .Margin = New Padding(0, 4, 8, 0), .Font = Theme.UiFont}
    Private ReadOnly btnConnect As Button = MakeButton("Σύνδεση", ButtonKind.Primary)
    Private ReadOnly dot As New StatusDot()
    Private ReadOnly lblStatus As New Label() With {.AutoSize = True, .ForeColor = Theme.Muted, .Text = "Αποσυνδεδεμένο", .Margin = New Padding(0, 8, 0, 0)}
    Private ReadOnly btnTerminal As Button = MakeButton("Τερματικό", ButtonKind.Secondary, IcoCommand)
    Private ReadOnly btnDesktop As Button = MakeButton("Επιφάνεια εργασίας", ButtonKind.Secondary, IcoDesktop)
    Private ReadOnly btnMore As Button = MakeButton("", ButtonKind.Ghost, IcoMore)
    Private ReadOnly btnUpdate As Button = MakeButton("Νέα έκδοση", ButtonKind.Primary, IcoDownload)
    Private _update As ReleaseInfo
    Private ReadOnly menuMore As New ContextMenuStrip()
    Private ReadOnly miEdit As New ToolStripMenuItem("Ρυθμίσεις server…")
    Private ReadOnly miDelete As New ToolStripMenuItem("Διαγραφή server")

    ' ---- navigation & pages ----
    Private ReadOnly nav As New Panel() With {.Dock = DockStyle.Left, .Width = 210, .BackColor = Theme.Surface, .Padding = New Padding(0, 12, 1, 0)}
    Private ReadOnly content As New Panel() With {.Dock = DockStyle.Fill, .BackColor = Theme.Back}
    Private ReadOnly _navButtons As New Dictionary(Of PageBase, NavButton)
    Private ReadOnly pageOverview As OverviewPage
    Private ReadOnly pageHardware As HardwarePage
    Private ReadOnly pageServices As ServicesPage
    Private ReadOnly pageCommands As CommandsPage
    Private ReadOnly pageFiles As FilesPage
    Private ReadOnly pageAlerts As AlertsPage
    Private _current As PageBase
    Private ReadOnly _addons As New AddonManager()
    Private ReadOnly _addonPages As New Dictionary(Of AddonPage, AddonPageHost)
    Private _addonCheck As AddonUpdateCheckResult
    Private ReadOnly miAddons As New ToolStripMenuItem("Πρόσθετα…")

    Private ReadOnly pollTimer As New System.Windows.Forms.Timer()
    Private ReadOnly tray As New NotifyIcon()

    Public Sub New(showSignal As EventWaitHandle)
        _showSignal = showSignal
        Text = "Oracle Server Dashboard"
        Icon = Program.AppIcon()
        AutoScaleDimensions = New SizeF(96.0F, 96.0F)
        AutoScaleMode = AutoScaleMode.Dpi
        Font = Theme.UiFont
        BackColor = Theme.Back
        Size = New Size(1200, 780)
        MinimumSize = New Size(1060, 640)
        StartPosition = FormStartPosition.CenterScreen

        pageOverview = New OverviewPage(Me)
        pageHardware = New HardwarePage(Me)
        pageServices = New ServicesPage(Me)
        pageCommands = New CommandsPage(Me)
        pageFiles = New FilesPage(Me)
        pageAlerts = New AlertsPage(Me)

        ' Add-ons: finish pending removals/updates, then start the enabled ones (their pages go in the menu).
        Try
            _addons.ApplyPending()
            _addons.LoadAll(Me)
        Catch ex As Exception
            ' a broken add-ons folder must never stop the app
        End Try

        BuildUi()
        LoadProfiles()
        ShowPage(pageOverview)

        AddHandler pollTimer.Tick, AddressOf OnPollTick
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal,
            Sub(state, timedOut)
                If IsHandleCreated Then BeginInvoke(Sub() ShowFromTray())
            End Sub, Nothing, Timeout.Infinite, False)
    End Sub

    ' ================= IHost =================

    Private ReadOnly Property Session As SshSession Implements IHost.Session
        Get
            Return _session
        End Get
    End Property

    Private ReadOnly Property Profile As ServerProfile Implements IHost.Profile
        Get
            Return _active
        End Get
    End Property

    Private ReadOnly Property Token As CancellationToken Implements IHost.Token
        Get
            Return _cts.Token
        End Get
    End Property

    Private Async Function RunOnCommandsPageAsync(title As String, script As String) As Task(Of Integer) Implements IHost.RunOnCommandsPageAsync
        ShowPage(pageCommands)
        If pageCommands.IsBusy Then
            MessageBox.Show(Me, "Τρέχει ήδη μια εντολή στη σελίδα Εντολές. Περιμένετε να τελειώσει ή πατήστε Διακοπή.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return -1
        End If
        Return Await pageCommands.RunScriptAsync(title, script)
    End Function

    ' ================= UI =================

    Private Sub BuildUi()
        ' Header
        Dim header As New Panel() With {.Dock = DockStyle.Top, .Height = 60, .BackColor = Theme.Surface, .Padding = New Padding(16, 12, 16, 10)}
        AddHandler header.Paint, Sub(s, e)
                                     Using p As New Pen(Theme.Border)
                                         e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1)
                                     End Using
                                 End Sub
        Dim headGrid As New TableLayoutPanel() With {.Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1, .BackColor = Theme.Surface, .Margin = Padding.Empty}
        headGrid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        headGrid.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
        ' One row that fills the header height: without it the row grows to the left panel's default
        ' height (100 px) and the right-hand buttons are centred below the visible header.
        headGrid.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        Dim leftFlow As New FlowLayoutPanel() With {.Dock = DockStyle.Fill, .WrapContents = False, .BackColor = Theme.Surface, .Margin = Padding.Empty}
        Dim logo As New PictureBox() With {.Size = New Size(28, 28), .SizeMode = PictureBoxSizeMode.Zoom, .Image = Icon.ToBitmap(), .Margin = New Padding(0, 2, 10, 0)}
        Dim title As New Label() With {.Text = "Oracle Server Dashboard", .AutoSize = True, .Font = Theme.TitleFont, .ForeColor = Theme.Text, .Margin = New Padding(0, 3, 20, 0)}
        dot.Margin = New Padding(14, 12, 6, 0)
        btnConnect.Margin = New Padding(0, 3, 0, 0)
        leftFlow.Controls.AddRange({logo, title, cboServer, btnConnect, dot, lblStatus})
        Dim rightFlow As New FlowLayoutPanel() With {.AutoSize = True, .WrapContents = False, .BackColor = Theme.Surface, .Anchor = AnchorStyles.Right, .Margin = Padding.Empty}
        btnTerminal.Margin = New Padding(0, 3, 6, 0)
        btnDesktop.Margin = New Padding(0, 3, 6, 0)
        btnMore.Margin = New Padding(0, 3, 0, 0)
        btnMore.Padding = New Padding(4, 3, 4, 3)
        btnUpdate.Margin = New Padding(0, 3, 12, 0)
        btnUpdate.Visible = False
        rightFlow.Controls.AddRange({btnUpdate, btnTerminal, btnDesktop, btnMore})
        headGrid.Controls.Add(leftFlow, 0, 0)
        headGrid.Controls.Add(rightFlow, 1, 0)
        header.Controls.Add(headGrid)

        Dim tips As New ToolTip()
        tips.SetToolTip(btnTerminal, "Πλήρες τερματικό SSH (nano, htop κ.λπ.) στο Windows Terminal")
        tips.SetToolTip(btnDesktop, "Γραφικό περιβάλλον του server μέσω Απομακρυσμένης επιφάνειας εργασίας, μέσα από το SSH")
        tips.SetToolTip(btnMore, "Περισσότερα")

        menuMore.Items.Add("Νέος server…", Nothing, Sub() NewProfile())
        menuMore.Items.Add(miEdit)
        menuMore.Items.Add(miDelete)
        menuMore.Items.Add(New ToolStripSeparator())
        AddHandler miAddons.Click, Sub() ShowAddons()
        menuMore.Items.Add(miAddons)
        menuMore.Items.Add("Έλεγχος για ενημερώσεις", Nothing, Async Sub() Await CheckUpdateAsync(True))
        menuMore.Items.Add("Σχετικά", Nothing, Sub() ShowAbout())
        menuMore.Items.Add("Έξοδος", Nothing, Sub() ExitApp())
        AddHandler miEdit.Click, Sub() EditProfile()
        AddHandler miDelete.Click, Sub() DeleteProfile()
        AddHandler btnMore.Click, Sub() menuMore.Show(btnMore, New Point(btnMore.Width - menuMore.Width, btnMore.Height))

        AddHandler btnConnect.Click, Sub() ToggleConnect()
        AddHandler cboServer.SelectedIndexChanged, Sub() UpdateHeader()
        AddHandler btnTerminal.Click, Sub() OpenTerminal()
        AddHandler btnDesktop.Click, Async Sub() Await OpenDesktopAsync()
        AddHandler btnUpdate.Click, Sub() ShowUpdate()

        ' Navigation (Dock=Top items are added bottom-up)
        AddHandler nav.Paint, Sub(s, e)
                                  Using p As New Pen(Theme.Border)
                                      e.Graphics.DrawLine(p, nav.Width - 1, 0, nav.Width - 1, nav.Height)
                                  End Using
                              End Sub
        Dim pages As New List(Of (Page As PageBase, Caption As String, Glyph As String)) From {
            (pageOverview, "Επισκόπηση", IcoHome),
            (pageHardware, "Υλικό", IcoChip),
            (pageServices, "Υπηρεσίες", IcoServices),
            (pageCommands, "Εντολές", IcoCommand),
            (pageFiles, "Αρχεία", IcoFolder),
            (pageAlerts, "Ειδοποιήσεις", IcoBell)}
        Dim builtIn = pages.Count
        For Each entry In _addons.Entries.Where(Function(x) x.Loaded)
            For Each ap In entry.Pages
                Dim host As New AddonPageHost(Me, ap)
                _addonPages(ap) = host
                pages.Add((host, ap.Title, ap.Glyph))
            Next
        Next
        ' Dock=Top items are added bottom-up.
        For i = pages.Count - 1 To 0 Step -1
            Dim pg = pages(i).Page
            Dim nb As New NavButton(pages(i).Caption, pages(i).Glyph)
            AddHandler nb.Click, Sub() ShowPage(pg)
            _navButtons(pg) = nb
            nav.Controls.Add(nb)
            content.Controls.Add(pg)
            If i = builtIn Then
                nav.Controls.Add(New Label() With {.Text = "ΠΡΟΣΘΕΤΑ", .Dock = DockStyle.Top, .Height = 34, .ForeColor = Theme.Muted,
                                                   .Font = New Font(Theme.UiFont.FontFamily, 7.5F, FontStyle.Bold), .TextAlign = ContentAlignment.BottomLeft,
                                                   .Padding = New Padding(20, 0, 0, 4)})
            End If
        Next
        nav.AutoScroll = True
        Dim version = GetType(MainForm).Assembly.GetName().Version
        nav.Controls.Add(New Label() With {.Dock = DockStyle.Bottom, .Height = 30, .ForeColor = Theme.Muted, .TextAlign = ContentAlignment.MiddleLeft,
                                           .Padding = New Padding(18, 0, 0, 0), .Text = $"Έκδοση {version.Major}.{version.Minor}.{version.Build}"})
        AddHandler pageAlerts.UnreadChanged, Sub(n)
                                                 _navButtons(pageAlerts).Badge = n
                                                 _navButtons(pageAlerts).Invalidate()
                                             End Sub

        Controls.Add(content)
        Controls.Add(nav)
        Controls.Add(header)

        ' Tray
        tray.Icon = Icon
        tray.Text = "Oracle Server Dashboard"
        tray.Visible = True
        Dim trayMenu As New ContextMenuStrip()
        trayMenu.Items.Add("Εμφάνιση", Nothing, Sub() ShowFromTray())
        trayMenu.Items.Add("Έξοδος", Nothing, Sub() ExitApp())
        tray.ContextMenuStrip = trayMenu
        AddHandler tray.MouseClick, Sub(s, e)
                                        If e.Button = MouseButtons.Left Then ShowFromTray()
                                    End Sub
        AddHandler tray.BalloonTipClicked, Sub()
                                               ShowFromTray()
                                               ShowPage(pageAlerts)
                                           End Sub
    End Sub

    Private Sub ShowPage(page As PageBase)
        If _current Is page Then Return
        _current = page
        content.SuspendLayout()
        For Each kv In _navButtons
            kv.Value.Selected = kv.Key Is page
            kv.Key.Visible = kv.Key Is page
        Next
        content.ResumeLayout()
        page.OnShown()
    End Sub

    Private Sub SetStatus(text As String, color As Color)
        lblStatus.Text = text
        dot.DotColor = color
    End Sub

    Private Sub UpdateHeader()
        Dim connected = _session IsNot Nothing
        If _profiles.Count = 0 AndAlso Not connected Then
            btnConnect.Text = "Προσθήκη server"
        Else
            btnConnect.Text = If(connected, "Αποσύνδεση", "Σύνδεση")
        End If
        Theme.ApplyKind(btnConnect, If(connected, ButtonKind.Secondary, ButtonKind.Primary))
        btnConnect.Font = If(connected, Theme.UiFont, Theme.UiFontBold)
        cboServer.Enabled = Not connected AndAlso _profiles.Count > 0
        cboServer.Visible = _profiles.Count > 0
        btnTerminal.Enabled = connected
        btnDesktop.Enabled = connected
        miEdit.Enabled = SelectedProfile IsNot Nothing
        miDelete.Enabled = SelectedProfile IsNot Nothing
    End Sub

    ' ================= profiles =================

    Private Sub LoadProfiles()
        _profiles = _store.Load()
        RefreshProfileCombo(If(_profiles.Count > 0, _profiles(0), Nothing))
    End Sub

    Private Sub RefreshProfileCombo(selectProfile As ServerProfile)
        cboServer.Items.Clear()
        For Each p In _profiles
            cboServer.Items.Add(p)
        Next
        If selectProfile IsNot Nothing Then cboServer.SelectedItem = selectProfile
        UpdateHeader()
    End Sub

    Private ReadOnly Property SelectedProfile As ServerProfile
        Get
            Return TryCast(cboServer.SelectedItem, ServerProfile)
        End Get
    End Property

    Private Sub SaveProfiles() Implements IHost.SaveProfiles
        Try
            _store.Save(_profiles)
        Catch ex As Exception
            MessageBox.Show(Me, "Δεν αποθηκεύτηκαν οι ρυθμίσεις: " & ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error)
        End Try
    End Sub

    Private Sub NewProfile()
        Dim p As New ServerProfile With {.KeyPath = GuessKeyPath()}
        Using f As New ProfileForm(p, True)
            If f.ShowDialog(Me) <> DialogResult.OK Then Return
        End Using
        _profiles.Add(p)
        SaveProfiles()
        RefreshProfileCombo(p)
    End Sub

    Private Sub EditProfile()
        Dim p = SelectedProfile
        If p Is Nothing Then Return
        Dim copy = p.Clone()
        Using f As New ProfileForm(copy, False)
            If f.ShowDialog(Me) <> DialogResult.OK Then Return
        End Using
        Dim wasConnected = _active Is p
        If wasConnected Then Disconnect()
        _profiles(_profiles.IndexOf(p)) = copy
        SaveProfiles()
        RefreshProfileCombo(copy)
        If wasConnected Then Connect()
    End Sub

    Private Sub DeleteProfile()
        Dim p = SelectedProfile
        If p Is Nothing Then Return
        If MessageBox.Show(Me, $"Διαγραφή του «{p.Name}» από την εφαρμογή;{Environment.NewLine}Ο ίδιος ο server δεν επηρεάζεται.", Text,
                           MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) <> DialogResult.Yes Then Return
        If _active Is p Then Disconnect()
        ' Remove the terminal's private copy of the key, unless another server uses the same key.
        If p.Auth = AuthMode.PrivateKey AndAlso Not _profiles.Any(Function(o) o IsNot p AndAlso String.Equals(o.KeyPath, p.KeyPath, StringComparison.OrdinalIgnoreCase)) Then
            Launchers.ForgetKeyCopy(p.KeyPath)
        End If
        _profiles.Remove(p)
        SaveProfiles()
        RefreshProfileCombo(If(_profiles.Count > 0, _profiles(0), Nothing))
    End Sub

    Private Shared Function GuessKeyPath() As String
        Dim dir = IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh")
        For Each keyName In {"id_ed25519", "id_rsa", "id_ecdsa"}
            Dim f = IO.Path.Combine(dir, keyName)
            If IO.File.Exists(f) Then Return f
        Next
        Return ""
    End Function

    Private Sub ShowAbout()
        Dim v = GetType(MainForm).Assembly.GetName().Version
        MessageBox.Show(Me, $"Oracle Server Dashboard {v.Major}.{v.Minor}.{v.Build}{Environment.NewLine}{Environment.NewLine}" &
                        "Παρακολούθηση και διαχείριση Linux server μέσω SSH." & Environment.NewLine &
                        "github.com/polemarxos/Oracle-Server-Dashboard", Text, MessageBoxButtons.OK, MessageBoxIcon.Information)
    End Sub

    ' ================= connection & polling =================

    Private Sub ToggleConnect()
        If _session IsNot Nothing Then
            Disconnect()
        ElseIf _profiles.Count = 0 Then
            NewProfile()
        Else
            Connect()
        End If
    End Sub

    Private Sub Connect()
        Dim p = SelectedProfile
        If p Is Nothing Then Return
        _active = p
        _cts = New CancellationTokenSource()
        _session = New SshSession(p, AddressOf AskTrustHostKey)
        _alerts.Reset()
        _prev = Nothing
        _desktop = Nothing
        _everSucceeded = False
        SetStatus($"Σύνδεση στο {p.Host}…", Theme.Warning)
        pollTimer.Interval = Math.Max(2, p.PollSeconds) * 1000
        pollTimer.Start()
        UpdateHeader()
        NotifyPages()
        OnPollTick(Nothing, EventArgs.Empty)
    End Sub

    Private Sub Disconnect()
        pollTimer.Stop()
        _cts.Cancel()
        Dim s = _session
        _session = Nothing
        _active = Nothing
        _desktop = Nothing
        If s IsNot Nothing Then Task.Run(Sub() s.Dispose())
        SetStatus("Αποσυνδεδεμένο", Theme.Muted)
        tray.Text = "Oracle Server Dashboard"
        UpdateHeader()
        NotifyPages()
    End Sub

    Private Sub NotifyPages()
        For Each pg In _navButtons.Keys
            pg.OnConnectionChanged()
        Next
        _current?.OnShown()
        _addons.RaiseConnectionChanged()
    End Sub

    ''' <summary>Called from an SSH thread the first time a server is seen.</summary>
    Private Function AskTrustHostKey(fingerprint As String) As Boolean
        Dim answer = DialogResult.No
        Dim host = _active?.Host
        Invoke(Sub()
                   ShowFromTray()
                   answer = MessageBox.Show(Me,
                       $"Πρώτη σύνδεση στο {host}.{Environment.NewLine}{Environment.NewLine}Κλειδί server:{Environment.NewLine}SHA256:{fingerprint}{Environment.NewLine}{Environment.NewLine}" &
                       "Αν θέλετε να το ελέγξετε, τρέξτε στον server:" & Environment.NewLine &
                       "ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub" & Environment.NewLine & Environment.NewLine &
                       "Εμπιστεύεστε αυτόν τον server; Το κλειδί θα αποθηκευτεί και θα ελέγχεται σε κάθε σύνδεση.",
                       Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2)
               End Sub)
        Return answer = DialogResult.Yes
    End Function

    Private Async Sub OnPollTick(sender As Object, e As EventArgs)
        Dim session = _session
        Dim p = _active
        If session Is Nothing OrElse p Is Nothing OrElse _polling Then Return
        _polling = True
        Try
            Dim res = Await session.RunAsync(MetricsParser.PollScript, TimeSpan.FromSeconds(15), _cts.Token)
            If session IsNot _session Then Return
            SaveIfKeyLearned(session)
            Dim snap = MetricsParser.Parse(res.Output)
            Dim rates = If(_prev IsNot Nothing, MetricsParser.ComputeRates(_prev, snap), Nothing)
            _prev = snap
            Dim first = Not _everSucceeded
            _everSucceeded = True
            pageOverview.ShowSnapshot(p, snap, rates)
            HandleAlerts(_alerts.PollSucceeded(p, snap, rates))
            SetStatus($"Συνδεδεμένο · {DateTime.Now:HH:mm:ss}", Theme.Success)
            Dim cpuTxt = If(rates IsNot Nothing, Fmt.Percent(rates.CpuPercent), "…")
            Dim tip = $"{p.Name}: CPU {cpuTxt} · RAM {Fmt.Percent(snap.RamPercent)}"
            tray.Text = If(tip.Length > 127, tip.Substring(0, 127), tip)
            If first Then Await DetectDesktopAsync()
        Catch ex As OperationCanceledException When _cts.IsCancellationRequested
            ' disconnected by the user
        Catch ex As Exception
            If session IsNot _session Then Return
            If Not _everSucceeded AndAlso IsFatal(ex) Then
                ' Wrong key, wrong password, untrusted or changed host key: retrying won't help.
                Disconnect()
                MessageBox.Show(Me, Friendly(ex), Text, MessageBoxButtons.OK,
                                If(TypeOf ex Is HostKeyChangedException, MessageBoxIcon.Error, MessageBoxIcon.Warning))
                Return
            End If
            SetStatus("Χωρίς απάντηση · " & Friendly(ex), Theme.Danger)
            pageOverview.ShowOffline(Friendly(ex))
            HandleAlerts(_alerts.PollFailed(p, Friendly(ex)))
            tray.Text = "Oracle Server Dashboard: χωρίς απάντηση"
        Finally
            _polling = False
        End Try
    End Sub

    Private Sub SaveIfKeyLearned(session As SshSession)
        If session.ProfileChanged Then
            session.ProfileChanged = False
            SaveProfiles()
        End If
    End Sub

    Private Shared Function IsFatal(ex As Exception) As Boolean
        Return TypeOf ex Is SshAuthenticationException OrElse TypeOf ex Is HostKeyChangedException OrElse
               TypeOf ex Is OperationCanceledException OrElse TypeOf ex Is InvalidOperationException OrElse
               TypeOf ex Is SshPassPhraseNullOrEmptyException OrElse
               (TypeOf ex Is SshException AndAlso ex.Message.Contains("key", StringComparison.OrdinalIgnoreCase))
    End Function

    Public Function Friendly(ex As Exception) As String Implements IHost.Friendly
        Select Case True
            Case TypeOf ex Is SshAuthenticationException
                Return "Η σύνδεση απορρίφθηκε: λάθος χρήστης, κλειδί ή κωδικός."
            Case TypeOf ex Is SshPassPhraseNullOrEmptyException
                Return "Το κλειδί έχει passphrase. Γράψτε το στις ρυθμίσεις του server."
            Case TypeOf ex Is SshOperationTimeoutException, TypeOf ex Is TimeoutException
                Return "Ο server δεν απάντησε εγκαίρως."
            Case TypeOf ex Is System.Net.Sockets.SocketException
                Return "Δεν υπάρχει σύνδεση με τον server (" & ex.Message & ")."
            Case TypeOf ex Is SshConnectionException
                Return "Η σύνδεση SSH έκλεισε (" & ex.Message & ")."
            Case Else
                Return ex.Message
        End Select
    End Function

    Private Sub HandleAlerts(events As List(Of AlertEvent))
        For Each ev In events
            pageAlerts.Add(ev)
            tray.ShowBalloonTip(8000, ev.Title, ev.Message, If(ev.IsProblem, ToolTipIcon.Warning, ToolTipIcon.Info))
        Next
    End Sub

    ' ================= terminal & desktop =================

    Private Sub OpenTerminal()
        If _active Is Nothing Then Return
        Dim ssh = Tools.FindSsh()
        If ssh Is Nothing Then
            If MessageBox.Show(Me, "Για το τερματικό χρειάζεται το OpenSSH, που δεν υπάρχει σε αυτόν τον υπολογιστή." & Environment.NewLine & Environment.NewLine &
                               "Να κατέβει το OpenSSH της Microsoft (περίπου 6 MB) στον φάκελο «tools» δίπλα στην εφαρμογή;",
                               Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then Return
            Using f As New ToolDownloadForm()
                Dim r = f.ShowDialog(Me)
                If r = DialogResult.Abort Then
                    Dim msg = f.Error.Message
                    If TypeOf f.Error Is UnauthorizedAccessException Then msg = "Δεν επιτρέπεται εγγραφή στον φάκελο της εφαρμογής (" & Tools.AppDir & "). Μετακινήστε την εφαρμογή σε φάκελο σας, π.χ. στα Έγγραφα."
                    MessageBox.Show(Me, "Η λήψη απέτυχε: " & msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
                    Return
                End If
                If r <> DialogResult.OK Then Return
                ssh = f.ResultPath
            End Using
        End If
        Try
            Launchers.OpenTerminal(ssh, _active, _profiles)
        Catch ex As Exception
            MessageBox.Show(Me, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
        End Try
    End Sub

    Private Async Function DetectDesktopAsync() As Task(Of DesktopInfo)
        Dim session = _session
        If session Is Nothing Then Return Nothing
        Try
            Dim res = Await session.RunAsync(Desktop.DetectCommand, TimeSpan.FromSeconds(15), _cts.Token)
            If session IsNot _session Then Return Nothing
            _desktop = Desktop.Parse(res.Output)
            pageOverview.ShowDesktop(_desktop)
            Return _desktop
        Catch ex As Exception
            Return Nothing
        End Try
    End Function

    Private Async Function OpenDesktopAsync() As Task
        Dim session = _session
        If session Is Nothing Then Return
        btnDesktop.Enabled = False
        Try
            Dim d = Await DetectDesktopAsync()
            If d Is Nothing Then
                MessageBox.Show(Me, "Δεν ήταν δυνατός ο έλεγχος του server.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
                Return
            End If

            If Not d.HasDesktop OrElse Not d.XrdpInstalled Then
                Dim pw As String
                Using f As New DesktopSetupForm(_active.User)
                    If f.ShowDialog(Me) <> DialogResult.OK Then Return
                    pw = f.NewPassword
                End Using
                Dim code = Await RunOnCommandsPageAsync("Εγκατάσταση desktop (XFCE + xrdp)", Desktop.InstallScript(_active.User, pw))
                If code <> 0 Then
                    If code <> -1 Then MessageBox.Show(Me, "Η εγκατάσταση δεν ολοκληρώθηκε. Δείτε τα μηνύματα στη σελίδα Εντολές.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
                    Return
                End If
                d = Await DetectDesktopAsync()
                If d Is Nothing OrElse Not d.Ready Then Return
            ElseIf Not d.XrdpActive Then
                If MessageBox.Show(Me, "Το desktop υπάρχει αλλά το xrdp είναι σταματημένο. Να ξεκινήσει;", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then Return
                If Await RunOnCommandsPageAsync("Εκκίνηση xrdp", Desktop.StartXrdpCommand) <> 0 Then Return
                d = Await DetectDesktopAsync()
                If d Is Nothing OrElse Not d.Ready Then Return
            End If

            If d.ExposedToNetwork Then
                Dim answer = MessageBox.Show(Me, "Το xrdp του server ακούει σε όλο το δίκτυο, όχι μόνο τοπικά. Αν η θύρα 3389 είναι ανοιχτή στο Oracle Cloud, " &
                                             "μπορεί να δεχτεί επιθέσεις από το internet." & Environment.NewLine & Environment.NewLine &
                                             "Να ρυθμιστεί ώστε να ακούει μόνο τοπικά; Η σύνδεση από αυτή την εφαρμογή θα συνεχίσει να δουλεύει.",
                                             Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning)
                If answer = DialogResult.Cancel Then Return
                If answer = DialogResult.Yes Then
                    Await RunOnCommandsPageAsync("Το xrdp μόνο τοπικά", Desktop.LocalOnlyFixScript)
                    Await DetectDesktopAsync()
                End If
            End If

            Dim port = Await Task.Run(Function() session.StartTunnel(Desktop.RdpPort))
            Launchers.OpenRemoteDesktop(port)
            SetStatus($"Desktop ανοιχτό μέσω SSH (127.0.0.1:{port})", Theme.Success)
        Catch ex As Exception When Not TypeOf ex Is OperationCanceledException
            MessageBox.Show(Me, "Δεν άνοιξε το desktop: " & Friendly(ex), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
        Finally
            btnDesktop.Enabled = _session IsNot Nothing
        End Try
    End Function

    ' ================= self-update =================

    Protected Overrides Async Sub OnShown(e As EventArgs)
        MyBase.OnShown(e)
        Await Task.Delay(3000)
        Await CheckUpdateAsync(False)
        Await CheckAddonUpdatesAsync()
    End Sub

    ''' <summary>Asks GitHub for a newer release. Quiet at start-up; with messages when the user asked.</summary>
    Private Async Function CheckUpdateAsync(userAsked As Boolean) As Task
        Try
            _update = Await Updater.CheckAsync(CancellationToken.None)
        Catch ex As Exception
            If userAsked Then MessageBox.Show(Me, "Δεν ήταν δυνατός ο έλεγχος για ενημερώσεις: " & ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
            Return
        End Try
        If IsDisposed Then Return
        btnUpdate.Visible = _update IsNot Nothing
        If _update IsNot Nothing Then
            btnUpdate.Text = "Νέα έκδοση " & _update.Version.ToString(3)
            If userAsked Then ShowUpdate()
        ElseIf userAsked Then
            MessageBox.Show(Me, $"Έχετε την πιο πρόσφατη έκδοση ({Updater.CurrentVersion.ToString(3)}).", Text, MessageBoxButtons.OK, MessageBoxIcon.Information)
        End If
    End Function

    Private Sub ShowUpdate()
        If _update Is Nothing Then Return
        If pageCommands.IsBusy Then
            MessageBox.Show(Me, "Τρέχει μια εντολή στη σελίδα Εντολές. Περιμένετε να τελειώσει πριν από την ενημέρωση.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        Dim exe As String
        Using f As New UpdateForm(_update)
            If f.ShowDialog(Me) <> DialogResult.OK Then Return
            exe = f.InstalledExe
        End Using
        Try
            Updater.StartUpdated(exe)
        Catch ex As Exception
            MessageBox.Show(Me, "Η νέα έκδοση εγκαταστάθηκε, αλλά δεν ξεκίνησε αυτόματα. Ανοίξτε την εφαρμογή ξανά." & Environment.NewLine & ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information)
        End Try
        ExitApp()
    End Sub

    ' ================= add-ons =================

    Private ReadOnly Property EnvSession As SshSession Implements IAddonEnvironment.Session
        Get
            Return _session
        End Get
    End Property

    Private ReadOnly Property EnvProfile As ServerProfile Implements IAddonEnvironment.Profile
        Get
            Return If(_session IsNot Nothing, _active, Nothing)
        End Get
    End Property

    Private ReadOnly Property EnvToken As CancellationToken Implements IAddonEnvironment.ConnectionToken
        Get
            Return _cts.Token
        End Get
    End Property

    Private ReadOnly Property UiControl As Control Implements IAddonEnvironment.UiControl
        Get
            Return Me
        End Get
    End Property

    Private Sub NotifyFromAddon(addonName As String, title As String, message As String, isProblem As Boolean) Implements IAddonEnvironment.NotifyFromAddon
        HandleAlerts(New List(Of AlertEvent) From {New AlertEvent With {
            .Key = "addon:" & addonName, .Title = $"{addonName}: {title}", .Message = message, .IsProblem = isProblem}})
    End Sub

    Private Sub ShowAddonPage(page As AddonPage) Implements IAddonEnvironment.ShowAddonPage
        Dim host As AddonPageHost = Nothing
        If page IsNot Nothing AndAlso _addonPages.TryGetValue(page, host) Then
            ShowFromTray()
            ShowPage(host)
        End If
    End Sub

    ''' <summary>Quiet check at start-up: tells the user (Ειδοποιήσεις + ⋯ menu) when add-on updates exist.</summary>
    Private Async Function CheckAddonUpdatesAsync() As Task
        Try
            _addonCheck = Await AddonUpdater.CheckAsync(_addons, CancellationToken.None)
        Catch
            Return
        End Try
        If IsDisposed Then Return
        Dim n = _addonCheck.Updates.Count
        miAddons.Text = If(n > 0, $"Πρόσθετα… ({n} ενημέρωση" & If(n = 1, ")", "ις)"), "Πρόσθετα…")
        If n > 0 Then
            HandleAlerts(New List(Of AlertEvent) From {New AlertEvent With {
                .Key = "addon-updates", .Title = "Ενημερώσεις πρόσθετων",
                .Message = String.Join(", ", _addonCheck.Updates.Select(Function(u) $"{u.Entry.DisplayName} {u.Release.Version.ToString(3)}")) & ". ⋯ → Πρόσθετα…",
                .IsProblem = False}})
        End If
    End Function

    Private Sub ShowAddons()
        Dim restart As Boolean
        Using f As New AddonsForm(_addons, _addonCheck)
            f.ShowDialog(Me)
            restart = f.RestartNeeded
        End Using
        If Not restart Then Return
        If MessageBox.Show(Me, "Οι αλλαγές στα πρόσθετα ισχύουν μετά από επανεκκίνηση της εφαρμογής. Επανεκκίνηση τώρα;", Text,
                           MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then Return
        If pageCommands.IsBusy Then
            MessageBox.Show(Me, "Τρέχει μια εντολή στη σελίδα Εντολές. Κάντε επανεκκίνηση όταν τελειώσει.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information)
            Return
        End If
        Try
            Updater.StartUpdated(Environment.ProcessPath)
        Catch ex As Exception
            MessageBox.Show(Me, "Ανοίξτε την εφαρμογή ξανά: " & ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information)
        End Try
        ExitApp()
    End Sub

    ' ================= window & tray =================

    Private Sub ShowFromTray()
        Show()
        If WindowState = FormWindowState.Minimized Then WindowState = FormWindowState.Normal
        Activate()
    End Sub

    Private Sub ExitApp()
        _exiting = True
        Close()
    End Sub

    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        ' While watching a server, the X button keeps the app in the tray so alerts still arrive.
        If Not _exiting AndAlso e.CloseReason = CloseReason.UserClosing AndAlso _session IsNot Nothing Then
            e.Cancel = True
            Hide()
            If Not _trayHintShown Then
                _trayHintShown = True
                tray.ShowBalloonTip(5000, "Oracle Server Dashboard", "Η παρακολούθηση συνεχίζεται εδώ. Δεξί κλικ → Έξοδος για τερματισμό.", ToolTipIcon.Info)
            End If
            Return
        End If
        MyBase.OnFormClosing(e)
    End Sub

    Protected Overrides Sub OnFormClosed(e As FormClosedEventArgs)
        pollTimer.Stop()
        _showWait?.Unregister(Nothing)
        _cts.Cancel()
        _addons.ShutdownAll()
        _session?.Dispose()
        tray.Visible = False
        tray.Dispose()
        MyBase.OnFormClosed(e)
    End Sub

End Class
