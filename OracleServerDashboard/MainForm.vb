Option Strict On
Option Explicit On

Imports System.Threading
Imports Renci.SshNet.Common
Imports OracleServerDashboard.Core

Public Class MainForm
    Inherits Form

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
    Private _cts As CancellationTokenSource
    Private ReadOnly _alerts As New AlertEvaluator()
    Private _services As New List(Of ServiceUnit)
    Private ReadOnly _showSignal As EventWaitHandle
    Private _showWait As RegisteredWaitHandle

    ' ---- controls ----
    Private ReadOnly cboProfiles As New ToolStripComboBox() With {.DropDownStyle = ComboBoxStyle.DropDownList, .AutoSize = False, .Width = 220}
    Private ReadOnly btnConnect As New ToolStripButton("Σύνδεση") With {.DisplayStyle = ToolStripItemDisplayStyle.Text}
    Private ReadOnly btnNew As New ToolStripButton("Νέος server")
    Private ReadOnly btnEdit As New ToolStripButton("Ρυθμίσεις")
    Private ReadOnly btnDelete As New ToolStripButton("Διαγραφή")
    Private ReadOnly lblStatus As New ToolStripStatusLabel("Αποσυνδεδεμένο") With {.Spring = True, .TextAlign = ContentAlignment.MiddleLeft}
    Private ReadOnly lblUpdated As New ToolStripStatusLabel("")
    Private ReadOnly tabs As New TabControl() With {.Dock = DockStyle.Fill}

    Private ReadOnly lblInfo As New Label() With {.AutoSize = True, .Padding = New Padding(6, 6, 6, 2)}
    Private ReadOnly tileCpu As New MetricTile("CPU")
    Private ReadOnly tileRam As New MetricTile("Μνήμη (RAM)")
    Private ReadOnly tileDisk As New MetricTile("Δίσκος (πιο γεμάτος)")
    Private ReadOnly tileLoad As New MetricTile("Φορτίο (load 1 λεπ.)") With {.GraphMax = 0}
    Private ReadOnly tileRx As New MetricTile("Δίκτυο ↓ λήψη") With {.GraphMax = 0}
    Private ReadOnly tileTx As New MetricTile("Δίκτυο ↑ αποστολή") With {.GraphMax = 0}
    Private ReadOnly lvDisks As New ListView() With {.View = View.Details, .FullRowSelect = True, .Dock = DockStyle.Fill, .HeaderStyle = ColumnHeaderStyle.Nonclickable}

    Private ReadOnly txtFilter As New TextBox() With {.PlaceholderText = "Αναζήτηση υπηρεσίας…", .Width = 240}
    Private ReadOnly chkOnlyActive As New CheckBox() With {.Text = "Μόνο ενεργές και failed", .AutoSize = True, .Checked = True}
    Private ReadOnly btnSvcRefresh As New Button() With {.Text = "Ανανέωση", .AutoSize = True}
    Private ReadOnly lvSvc As New ListView() With {.View = View.Details, .FullRowSelect = True, .Dock = DockStyle.Fill, .MultiSelect = False}
    Private ReadOnly btnStart As New Button() With {.Text = "Εκκίνηση", .AutoSize = True}
    Private ReadOnly btnStop As New Button() With {.Text = "Διακοπή", .AutoSize = True}
    Private ReadOnly btnRestart As New Button() With {.Text = "Επανεκκίνηση", .AutoSize = True}
    Private ReadOnly btnLogs As New Button() With {.Text = "Logs", .AutoSize = True}

    Private ReadOnly lvAlerts As New ListView() With {.View = View.Details, .FullRowSelect = True, .Dock = DockStyle.Fill}

    Private ReadOnly pollTimer As New System.Windows.Forms.Timer()
    Private ReadOnly tray As New NotifyIcon()

    Public Sub New(showSignal As EventWaitHandle)
        _showSignal = showSignal
        Text = "Oracle Server Dashboard"
        Icon = Program.AppIcon()
        AutoScaleDimensions = New SizeF(96.0F, 96.0F)
        AutoScaleMode = AutoScaleMode.Dpi
        Font = New Font("Segoe UI", 9.0F)
        Size = New Size(960, 680)
        MinimumSize = New Size(700, 480)
        StartPosition = FormStartPosition.CenterScreen

        BuildUi()
        LoadProfiles()

        AddHandler pollTimer.Tick, AddressOf OnPollTick
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal,
            Sub(state, timedOut)
                If IsHandleCreated Then BeginInvoke(Sub() ShowFromTray())
            End Sub, Nothing, Timeout.Infinite, False)
    End Sub

    ' ================= UI building =================

    Private Sub BuildUi()
        Dim tool As New ToolStrip() With {.GripStyle = ToolStripGripStyle.Hidden, .Padding = New Padding(6, 2, 6, 2)}
        tool.Items.AddRange({New ToolStripLabel("Server:"), cboProfiles, btnConnect, New ToolStripSeparator(), btnNew, btnEdit, btnDelete})
        AddHandler btnConnect.Click, Sub() ToggleConnect()
        AddHandler btnNew.Click, Sub() NewProfile()
        AddHandler btnEdit.Click, Sub() EditProfile()
        AddHandler btnDelete.Click, Sub() DeleteProfile()
        AddHandler cboProfiles.SelectedIndexChanged, Sub() UpdateButtons()

        Dim status As New StatusStrip()
        status.Items.AddRange({lblStatus, lblUpdated})

        ' Overview tab
        Dim flow As New TableLayoutPanel() With {.Dock = DockStyle.Fill, .AutoSize = True, .ColumnCount = 3, .RowCount = 2}
        For i = 1 To 3
            flow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 33.33F))
        Next
        flow.RowStyles.Add(New RowStyle(SizeType.AutoSize))
        flow.RowStyles.Add(New RowStyle(SizeType.AutoSize))
        For Each t In {tileCpu, tileRam, tileDisk, tileLoad, tileRx, tileTx}
            t.Dock = DockStyle.Fill
            flow.Controls.Add(t)
        Next
        lvDisks.Columns.Add("Σημείο", 200)
        lvDisks.Columns.Add("Συσκευή", 160)
        lvDisks.Columns.Add("Μέγεθος", 100, HorizontalAlignment.Right)
        lvDisks.Columns.Add("Χρήση", 100, HorizontalAlignment.Right)
        lvDisks.Columns.Add("Ελεύθερα", 100, HorizontalAlignment.Right)
        lvDisks.Columns.Add("%", 60, HorizontalAlignment.Right)
        Dim overview As New TableLayoutPanel() With {.Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 3}
        overview.RowStyles.Add(New RowStyle(SizeType.AutoSize))
        overview.RowStyles.Add(New RowStyle(SizeType.AutoSize))
        overview.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        overview.Controls.Add(lblInfo, 0, 0)
        overview.Controls.Add(flow, 0, 1)
        overview.Controls.Add(lvDisks, 0, 2)
        Dim tabOverview As New TabPage("Επισκόπηση") With {.Padding = New Padding(6)}
        tabOverview.Controls.Add(overview)

        ' Services tab
        Dim svcTop As New FlowLayoutPanel() With {.Dock = DockStyle.Top, .AutoSize = True, .Padding = New Padding(0, 0, 0, 4)}
        svcTop.Controls.AddRange({txtFilter, chkOnlyActive, btnSvcRefresh})
        chkOnlyActive.Margin = New Padding(10, 5, 10, 0)
        Dim svcBottom As New FlowLayoutPanel() With {.Dock = DockStyle.Bottom, .AutoSize = True, .Padding = New Padding(0, 4, 0, 0)}
        svcBottom.Controls.AddRange({btnStart, btnStop, btnRestart, btnLogs})
        lvSvc.Columns.Add("Υπηρεσία", 260)
        lvSvc.Columns.Add("Κατάσταση", 90)
        lvSvc.Columns.Add("Λεπτομέρεια", 90)
        lvSvc.Columns.Add("Περιγραφή", 400)
        Dim tabSvc As New TabPage("Υπηρεσίες") With {.Padding = New Padding(6)}
        tabSvc.Controls.Add(lvSvc) : tabSvc.Controls.Add(svcTop) : tabSvc.Controls.Add(svcBottom)
        AddHandler txtFilter.TextChanged, Sub() FillServices()
        AddHandler chkOnlyActive.CheckedChanged, Sub() FillServices()
        AddHandler btnSvcRefresh.Click, Async Sub() Await RefreshServicesAsync()
        AddHandler btnStart.Click, Async Sub() Await ServiceActionAsync(ServiceAction.Start)
        AddHandler btnStop.Click, Async Sub() Await ServiceActionAsync(ServiceAction.Stop)
        AddHandler btnRestart.Click, Async Sub() Await ServiceActionAsync(ServiceAction.Restart)
        AddHandler btnLogs.Click, Async Sub() Await ShowLogsAsync()
        AddHandler lvSvc.DoubleClick, Async Sub() Await ShowLogsAsync()
        AddHandler lvSvc.SelectedIndexChanged, Sub() UpdateButtons()

        ' Alerts tab
        lvAlerts.Columns.Add("Ώρα", 140)
        lvAlerts.Columns.Add("Server / θέμα", 240)
        lvAlerts.Columns.Add("Μήνυμα", 480)
        Dim btnClearAlerts As New Button() With {.Text = "Καθαρισμός", .AutoSize = True}
        AddHandler btnClearAlerts.Click, Sub() lvAlerts.Items.Clear()
        Dim alBottom As New FlowLayoutPanel() With {.Dock = DockStyle.Bottom, .AutoSize = True, .Padding = New Padding(0, 4, 0, 0)}
        alBottom.Controls.Add(btnClearAlerts)
        Dim tabAlerts As New TabPage("Ειδοποιήσεις") With {.Padding = New Padding(6)}
        tabAlerts.Controls.Add(lvAlerts) : tabAlerts.Controls.Add(alBottom)

        tabs.TabPages.AddRange({tabOverview, tabSvc, tabAlerts})
        AddHandler tabs.SelectedIndexChanged,
            Async Sub()
                If tabs.SelectedTab Is tabSvc AndAlso _session IsNot Nothing AndAlso _services.Count = 0 Then Await RefreshServicesAsync()
            End Sub

        Controls.Add(tabs)
        Controls.Add(tool)
        Controls.Add(status)

        ' Tray
        tray.Icon = Icon
        tray.Text = "Oracle Server Dashboard"
        tray.Visible = True
        Dim menu As New ContextMenuStrip()
        menu.Items.Add("Εμφάνιση", Nothing, Sub() ShowFromTray())
        menu.Items.Add("Έξοδος", Nothing, Sub() ExitApp())
        tray.ContextMenuStrip = menu
        AddHandler tray.MouseClick, Sub(s, e)
                                        If e.Button = MouseButtons.Left Then ShowFromTray()
                                    End Sub
        AddHandler tray.BalloonTipClicked, Sub() ShowFromTray()
    End Sub

    ' ================= profiles =================

    Private Sub LoadProfiles()
        _profiles = _store.Load()
        RefreshProfileCombo(If(_profiles.Count > 0, _profiles(0), Nothing))
    End Sub

    Private Sub RefreshProfileCombo(selectProfile As ServerProfile)
        cboProfiles.Items.Clear()
        For Each p In _profiles
            cboProfiles.Items.Add(p)
        Next
        If selectProfile IsNot Nothing Then cboProfiles.SelectedItem = selectProfile
        UpdateButtons()
    End Sub

    Private ReadOnly Property SelectedProfile As ServerProfile
        Get
            Return TryCast(cboProfiles.SelectedItem, ServerProfile)
        End Get
    End Property

    Private Sub SaveProfiles()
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
        If MessageBox.Show(Me, $"Διαγραφή του «{p.Name}»;", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) <> DialogResult.Yes Then Return
        If _active Is p Then Disconnect()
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

    Private Sub UpdateButtons()
        Dim connected = _session IsNot Nothing
        btnConnect.Text = If(connected, "Αποσύνδεση", "Σύνδεση")
        btnConnect.Enabled = connected OrElse SelectedProfile IsNot Nothing
        cboProfiles.Enabled = Not connected
        btnEdit.Enabled = SelectedProfile IsNot Nothing
        btnDelete.Enabled = SelectedProfile IsNot Nothing
        Dim hasSvc = connected AndAlso lvSvc.SelectedItems.Count = 1
        btnStart.Enabled = hasSvc : btnStop.Enabled = hasSvc : btnRestart.Enabled = hasSvc : btnLogs.Enabled = hasSvc
        btnSvcRefresh.Enabled = connected
    End Sub

    ' ================= connection & polling =================

    Private Sub ToggleConnect()
        If _session IsNot Nothing Then Disconnect() Else Connect()
    End Sub

    Private Sub Connect()
        Dim p = SelectedProfile
        If p Is Nothing Then Return
        _active = p
        _cts = New CancellationTokenSource()
        _session = New SshSession(p, AddressOf AskTrustHostKey)
        _alerts.Reset()
        _prev = Nothing
        _everSucceeded = False
        _services.Clear() : lvSvc.Items.Clear()
        For Each t In {tileCpu, tileRam, tileDisk, tileLoad, tileRx, tileTx}
            t.Clear()
        Next
        lblStatus.Text = $"Σύνδεση στο {p.Host}…"
        pollTimer.Interval = Math.Max(2, p.PollSeconds) * 1000
        pollTimer.Start()
        UpdateButtons()
        OnPollTick(Nothing, EventArgs.Empty)
    End Sub

    Private Sub Disconnect()
        pollTimer.Stop()
        _cts?.Cancel()
        Dim s = _session
        _session = Nothing
        _active = Nothing
        If s IsNot Nothing Then Task.Run(Sub() s.Dispose())
        lblStatus.Text = "Αποσυνδεδεμένο"
        lblUpdated.Text = ""
        tray.Text = "Oracle Server Dashboard"
        UpdateButtons()
    End Sub

    ''' <summary>Called from the SSH thread the first time a server is seen.</summary>
    Private Function AskTrustHostKey(fingerprint As String) As Boolean
        Dim answer = DialogResult.No
        Invoke(Sub()
                   ShowFromTray()
                   answer = MessageBox.Show(Me,
                       $"Πρώτη σύνδεση στο {_active?.Host}.{Environment.NewLine}{Environment.NewLine}Κλειδί server:{Environment.NewLine}SHA256:{fingerprint}{Environment.NewLine}{Environment.NewLine}" &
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
            If session IsNot _session Then Return ' disconnected meanwhile
            If session.NewlyTrustedFingerprint IsNot Nothing Then
                session.NewlyTrustedFingerprint = Nothing
                SaveProfiles()
            End If
            Dim snap = MetricsParser.Parse(res.Output)
            Dim rates = If(_prev IsNot Nothing, MetricsParser.ComputeRates(_prev, snap), Nothing)
            _prev = snap
            _everSucceeded = True
            ShowSnapshot(p, snap, rates)
            HandleAlerts(_alerts.PollSucceeded(p, snap, rates))
            lblStatus.Text = $"Συνδεδεμένο: {p.User}@{p.Host}"
            lblUpdated.Text = "Ενημέρωση " & DateTime.Now.ToString("HH:mm:ss")
        Catch ex As OperationCanceledException When _cts Is Nothing OrElse _cts.IsCancellationRequested
            ' user disconnected
        Catch ex As Exception
            If session IsNot _session Then Return
            If Not _everSucceeded AndAlso IsFatal(ex) Then
                ' Wrong key, wrong password, untrusted or changed host key: retrying won't help.
                Disconnect()
                MessageBox.Show(Me, Friendly(ex), Text, MessageBoxButtons.OK,
                                If(TypeOf ex Is HostKeyChangedException, MessageBoxIcon.Error, MessageBoxIcon.Warning))
                Return
            End If
            lblStatus.Text = "Σφάλμα: " & Friendly(ex)
            HandleAlerts(_alerts.PollFailed(p, Friendly(ex)))
            SetOfflineLook()
        Finally
            _polling = False
        End Try
    End Sub

    Private Shared Function IsFatal(ex As Exception) As Boolean
        Return TypeOf ex Is SshAuthenticationException OrElse TypeOf ex Is HostKeyChangedException OrElse
               TypeOf ex Is OperationCanceledException OrElse TypeOf ex Is InvalidOperationException OrElse
               TypeOf ex Is SshPassPhraseNullOrEmptyException OrElse TypeOf ex Is SshException AndAlso ex.Message.Contains("key", StringComparison.OrdinalIgnoreCase)
    End Function

    Private Shared Function Friendly(ex As Exception) As String
        Select Case True
            Case TypeOf ex Is SshAuthenticationException
                Return "Η σύνδεση απορρίφθηκε: λάθος χρήστης, κλειδί ή κωδικός."
            Case TypeOf ex Is SshPassPhraseNullOrEmptyException
                Return "Το κλειδί έχει passphrase. Γράψτε το στις ρυθμίσεις του server."
            Case TypeOf ex Is SshOperationTimeoutException, TypeOf ex Is TimeoutException
                Return "Ο server δεν απάντησε εγκαίρως."
            Case TypeOf ex Is System.Net.Sockets.SocketException
                Return "Δεν υπάρχει σύνδεση με τον server (" & ex.Message & ")."
            Case Else
                Return ex.Message
        End Select
    End Function

    Private Sub SetOfflineLook()
        tileCpu.SetValue("—", "Χωρίς απάντηση", 2)
        tray.Text = "Oracle Server Dashboard: χωρίς απάντηση"
    End Sub

    ' ================= showing data =================

    Private Sub ShowSnapshot(p As ServerProfile, s As Snapshot, r As Rates)
        lblInfo.Text = $"{s.Hostname}   •   {s.OsName}   •   πυρήνας {s.Kernel}   •   {s.CpuCores} πυρήνες CPU   •   σε λειτουργία {Fmt.Uptime(s.UptimeSeconds)}"

        If r IsNot Nothing Then
            tileCpu.SetValue(Fmt.Percent(r.CpuPercent), $"{s.CpuCores} πυρήνες", Level(r.CpuPercent, p.CpuAlertPercent))
            tileCpu.AddPoint(r.CpuPercent)
            tileRx.SetValue(Fmt.Speed(r.RxBytesPerSec), "σύνολο " & Fmt.Bytes(s.NetRxBytes), 0)
            tileRx.AddPoint(r.RxBytesPerSec)
            tileTx.SetValue(Fmt.Speed(r.TxBytesPerSec), "σύνολο " & Fmt.Bytes(s.NetTxBytes), 0)
            tileTx.AddPoint(r.TxBytesPerSec)
        Else
            tileCpu.SetValue("…", "μέτρηση", 0)
        End If

        Dim usedKb = s.MemTotalKb - s.MemAvailableKb
        Dim swapTxt = If(s.SwapTotalKb > 0, $" • swap {Fmt.Percent(s.SwapPercent)}", "")
        tileRam.SetValue(Fmt.Percent(s.RamPercent), $"{Fmt.Bytes(usedKb * 1024.0)} / {Fmt.Bytes(s.MemTotalKb * 1024.0)}{swapTxt}", Level(s.RamPercent, p.RamAlertPercent))
        tileRam.AddPoint(s.RamPercent)

        Dim worst = s.Disks.OrderByDescending(Function(d) d.UsedPercent).FirstOrDefault()
        If worst IsNot Nothing Then
            tileDisk.SetValue(Fmt.Percent(worst.UsedPercent), $"{worst.Mount} • ελεύθερα {Fmt.Bytes(worst.AvailBytes)}", Level(worst.UsedPercent, p.DiskAlertPercent))
            tileDisk.AddPoint(worst.UsedPercent)
        End If

        Dim cores = Math.Max(1, s.CpuCores)
        tileLoad.SetValue(s.Load1.ToString("0.00"), $"5′ {s.Load5:0.00} • 15′ {s.Load15:0.00}",
                          If(s.Load1 >= cores * 1.5, 2, If(s.Load1 >= cores, 1, 0)))
        tileLoad.AddPoint(s.Load1)

        lvDisks.BeginUpdate()
        lvDisks.Items.Clear()
        For Each d In s.Disks
            Dim it As New ListViewItem({d.Mount, d.Device, Fmt.Bytes(d.SizeBytes), Fmt.Bytes(d.UsedBytes), Fmt.Bytes(d.AvailBytes), Fmt.Percent(d.UsedPercent)})
            If d.UsedPercent >= p.DiskAlertPercent Then it.ForeColor = Color.Firebrick
            lvDisks.Items.Add(it)
        Next
        lvDisks.EndUpdate()

        Dim cpuTxt = If(r IsNot Nothing, Fmt.Percent(r.CpuPercent), "…")
        Dim tip = $"{p.Name}: CPU {cpuTxt} • RAM {Fmt.Percent(s.RamPercent)}"
        tray.Text = If(tip.Length > 127, tip.Substring(0, 127), tip)
    End Sub

    Private Shared Function Level(value As Double, limit As Integer) As Integer
        If value >= limit Then Return 2
        If value >= limit - 10 Then Return 1
        Return 0
    End Function

    Private Sub HandleAlerts(events As List(Of AlertEvent))
        For Each ev In events
            Dim it As New ListViewItem({DateTime.Now.ToString("dd/MM HH:mm:ss"), ev.Title, ev.Message})
            it.ForeColor = If(ev.IsProblem, Color.Firebrick, Color.SeaGreen)
            lvAlerts.Items.Insert(0, it)
            tray.ShowBalloonTip(8000, ev.Title, ev.Message, If(ev.IsProblem, ToolTipIcon.Warning, ToolTipIcon.Info))
        Next
        While lvAlerts.Items.Count > 500
            lvAlerts.Items.RemoveAt(lvAlerts.Items.Count - 1)
        End While
    End Sub

    ' ================= services =================

    Private Async Function RefreshServicesAsync() As Task
        Dim session = _session
        If session Is Nothing Then Return
        btnSvcRefresh.Enabled = False
        Try
            Dim res = Await session.RunAsync(Services.ListCommand, TimeSpan.FromSeconds(20), _cts.Token)
            If session IsNot _session Then Return
            _services = Services.ParseUnits(res.Output)
            FillServices()
        Catch ex As OperationCanceledException
        Catch ex As Exception
            MessageBox.Show(Me, "Δεν φορτώθηκαν οι υπηρεσίες: " & Friendly(ex), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
        Finally
            UpdateButtons()
        End Try
    End Function

    Private Sub FillServices()
        Dim selected = SelectedUnit()
        Dim q = txtFilter.Text.Trim()
        lvSvc.BeginUpdate()
        lvSvc.Items.Clear()
        For Each u In _services
            If chkOnlyActive.Checked AndAlso u.Active <> "active" AndAlso u.Active <> "failed" AndAlso u.Active <> "activating" Then Continue For
            If q.Length > 0 AndAlso u.Unit.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 AndAlso
               u.Description.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 Then Continue For
            Dim it As New ListViewItem({u.Unit, u.Active, u.SubState, u.Description}) With {.Tag = u}
            If u.Active = "failed" Then
                it.ForeColor = Color.Firebrick
            ElseIf u.Active <> "active" Then
                it.ForeColor = SystemColors.GrayText
            End If
            lvSvc.Items.Add(it)
            If u.Unit = selected Then it.Selected = True
        Next
        lvSvc.EndUpdate()
        UpdateButtons()
    End Sub

    Private Function SelectedUnit() As String
        If lvSvc.SelectedItems.Count <> 1 Then Return Nothing
        Return DirectCast(lvSvc.SelectedItems(0).Tag, ServiceUnit).Unit
    End Function

    Private Async Function ServiceActionAsync(action As ServiceAction) As Task
        Dim unit = SelectedUnit()
        Dim session = _session
        If unit Is Nothing OrElse session Is Nothing Then Return

        Dim verb = If(action = ServiceAction.Start, "εκκίνηση", If(action = ServiceAction.Stop, "διακοπή", "επανεκκίνηση"))
        Dim warn = ""
        If action <> ServiceAction.Start AndAlso (unit.StartsWith("ssh", StringComparison.Ordinal) OrElse unit.StartsWith("sshd", StringComparison.Ordinal)) Then
            warn = Environment.NewLine & Environment.NewLine & "Προσοχή: αυτή είναι η υπηρεσία SSH. Αν σταματήσει, θα χάσετε την πρόσβαση στον server μέχρι να την ξεκινήσετε από την κονσόλα του Oracle."
        End If
        If action <> ServiceAction.Start Then
            If MessageBox.Show(Me, $"Να γίνει {verb} της υπηρεσίας {unit};{warn}", Text, MessageBoxButtons.YesNo,
                               If(warn.Length > 0, MessageBoxIcon.Warning, MessageBoxIcon.Question), MessageBoxDefaultButton.Button2) <> DialogResult.Yes Then Return
        End If

        UseWaitCursor = True
        Try
            Dim res = Await session.RunAsync(Services.ActionCommand(action, unit), TimeSpan.FromSeconds(60), _cts.Token)
            If res.ExitCode <> 0 Then
                Dim msg = (res.Output & " " & res.Error).Trim()
                If msg.Contains("password is required", StringComparison.OrdinalIgnoreCase) OrElse msg.Contains("a terminal is required", StringComparison.OrdinalIgnoreCase) Then
                    msg = "Ο χρήστης χρειάζεται sudo χωρίς κωδικό για να ελέγχει υπηρεσίες." & Environment.NewLine & msg
                End If
                MessageBox.Show(Me, $"Η {verb} απέτυχε:{Environment.NewLine}{msg}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
            End If
        Catch ex As OperationCanceledException
        Catch ex As Exception
            MessageBox.Show(Me, Friendly(ex), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
        Finally
            UseWaitCursor = False
        End Try
        Await RefreshServicesAsync()
    End Function

    Private Async Function ShowLogsAsync() As Task
        Dim unit = SelectedUnit()
        Dim session = _session
        If unit Is Nothing OrElse session Is Nothing Then Return
        UseWaitCursor = True
        Try
            Dim res = Await session.RunAsync(Services.LogsCommand(unit, 300), TimeSpan.FromSeconds(30), _cts.Token)
            Using f As New LogForm("Logs — " & unit, res.Output)
                f.ShowDialog(Me)
            End Using
        Catch ex As OperationCanceledException
        Catch ex As Exception
            MessageBox.Show(Me, Friendly(ex), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
        Finally
            UseWaitCursor = False
        End Try
    End Function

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
        _cts?.Cancel()
        _session?.Dispose()
        tray.Visible = False
        tray.Dispose()
        MyBase.OnFormClosed(e)
    End Sub

End Class
