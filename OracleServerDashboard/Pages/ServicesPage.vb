Option Strict On
Option Explicit On

Imports OracleServerDashboard.Core

Public Class ServicesPage
    Inherits PageBase

    Private _services As New List(Of ServiceUnit)
    Private _loaded As Boolean
    Private ReadOnly txtFilter As TextBox = SearchBox("Αναζήτηση υπηρεσίας", 240)
    Private ReadOnly chkActive As New CheckBox() With {.Text = "Μόνο ενεργές και failed", .AutoSize = True, .Checked = True, .Margin = New Padding(0, 4, 10, 0), .BackColor = Theme.Surface}
    Private ReadOnly btnRefresh As Button = MakeButton("Ανανέωση", ButtonKind.Ghost, IcoRefresh)
    Private ReadOnly btnStart As Button = MakeButton("Εκκίνηση", ButtonKind.Secondary, IcoPlay)
    Private ReadOnly btnStop As Button = MakeButton("Διακοπή", ButtonKind.Secondary, IcoStop)
    Private ReadOnly btnRestart As Button = MakeButton("Επανεκκίνηση", ButtonKind.Secondary, IcoRefresh)
    Private ReadOnly btnLogs As Button = MakeButton("Logs", ButtonKind.Secondary, IcoFile)
    Private ReadOnly lv As New ListView()

    Public Sub New(host As IHost)
        MyBase.New(host, "Υπηρεσίες", "Υπηρεσίες systemd του server. Διπλό κλικ για τα logs.")

        Dim left As FlowLayoutPanel = Nothing, right As FlowLayoutPanel = Nothing
        Dim bar = Toolbar(left, right)
        left.Controls.AddRange({txtFilter, chkActive, btnRefresh})
        right.Controls.AddRange({btnStart, btnStop, btnRestart, btnLogs})
        btnLogs.Margin = Padding.Empty

        Theme.StyleList(lv)
        lv.Dock = DockStyle.Fill
        lv.MultiSelect = False
        lv.Columns.Add("Υπηρεσία", 280)
        lv.Columns.Add("Κατάσταση", 100)
        lv.Columns.Add("Λεπτομέρεια", 100)
        lv.Columns.Add("Περιγραφή", 420)

        Dim card As New Card() With {.Dock = DockStyle.Fill}
        card.Controls.Add(lv)
        card.Controls.Add(bar)
        Body.Controls.Add(card)

        AddHandler txtFilter.TextChanged, Sub() Fill()
        AddHandler chkActive.CheckedChanged, Sub() Fill()
        AddHandler btnRefresh.Click, Async Sub() Await RefreshAsync()
        AddHandler btnStart.Click, Async Sub() Await ActAsync(ServiceAction.Start)
        AddHandler btnStop.Click, Async Sub() Await ActAsync(ServiceAction.Stop)
        AddHandler btnRestart.Click, Async Sub() Await ActAsync(ServiceAction.Restart)
        AddHandler btnLogs.Click, Async Sub() Await LogsAsync()
        AddHandler lv.DoubleClick, Async Sub() Await LogsAsync()
        AddHandler lv.SelectedIndexChanged, Sub() UpdateButtons()
        UpdateButtons()
    End Sub

    Public Overrides Sub OnConnectionChanged()
        _services.Clear()
        _loaded = False
        lv.Items.Clear()
        UpdateButtons()
    End Sub

    Public Overrides Async Sub OnShown()
        If Connected() AndAlso Not _loaded Then Await RefreshAsync()
    End Sub

    Private Sub UpdateButtons()
        Dim one = Connected() AndAlso lv.SelectedItems.Count = 1
        btnStart.Enabled = one : btnStop.Enabled = one : btnRestart.Enabled = one : btnLogs.Enabled = one
        btnRefresh.Enabled = Connected()
    End Sub

    Public Async Function RefreshAsync() As Task
        Dim session = Host.Session
        If session Is Nothing Then Return
        btnRefresh.Enabled = False
        Try
            Dim res = Await session.RunAsync(Services.ListCommand, TimeSpan.FromSeconds(20), Host.Token)
            If session IsNot Host.Session Then Return
            _services = Services.ParseUnits(res.Output)
            _loaded = True
            Fill()
        Catch ex As OperationCanceledException
        Catch ex As Exception
            ShowWarning("Δεν φορτώθηκαν οι υπηρεσίες: " & Host.Friendly(ex))
        Finally
            UpdateButtons()
        End Try
    End Function

    Private Sub Fill()
        Dim selected = SelectedUnit()
        Dim q = txtFilter.Text.Trim()
        lv.BeginUpdate()
        lv.Items.Clear()
        Dim failed = 0
        For Each u In _services
            If u.Active = "failed" Then failed += 1
            If chkActive.Checked AndAlso u.Active <> "active" AndAlso u.Active <> "failed" AndAlso u.Active <> "activating" Then Continue For
            If q.Length > 0 AndAlso u.Unit.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 AndAlso
               u.Description.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 Then Continue For
            Dim it As New ListViewItem({u.Unit, StateText(u.Active), u.SubState, u.Description}) With {.Tag = u}
            If u.Active = "failed" Then
                it.ForeColor = Theme.Danger
            ElseIf u.Active <> "active" Then
                it.ForeColor = Theme.Muted
            End If
            lv.Items.Add(it)
            If u.Unit = selected Then it.Selected = True
        Next
        lv.EndUpdate()
        Subtitle = $"{_services.Count} υπηρεσίες" & If(failed > 0, $" · {failed} σε αποτυχία", "") & ". Διπλό κλικ για τα logs."
        UpdateButtons()
    End Sub

    Private Shared Function StateText(active As String) As String
        Select Case active
            Case "active" : Return "Ενεργή"
            Case "inactive" : Return "Ανενεργή"
            Case "failed" : Return "Απέτυχε"
            Case "activating" : Return "Ξεκινά"
            Case "deactivating" : Return "Σταματά"
            Case Else : Return active
        End Select
    End Function

    Private Function SelectedUnit() As String
        If lv.SelectedItems.Count <> 1 Then Return Nothing
        Return DirectCast(lv.SelectedItems(0).Tag, ServiceUnit).Unit
    End Function

    Private Async Function ActAsync(action As ServiceAction) As Task
        Dim unit = SelectedUnit()
        Dim session = Host.Session
        If unit Is Nothing OrElse session Is Nothing Then Return

        Dim verb = If(action = ServiceAction.Start, "εκκίνηση", If(action = ServiceAction.Stop, "διακοπή", "επανεκκίνηση"))
        Dim isSsh = unit = "ssh.service" OrElse unit = "sshd.service"
        If action <> ServiceAction.Start Then
            Dim msg = $"Να γίνει {verb} της υπηρεσίας {unit};"
            If isSsh AndAlso action = ServiceAction.Stop Then
                msg &= Environment.NewLine & Environment.NewLine & "Προσοχή: αυτή είναι η υπηρεσία SSH. Αν σταματήσει, θα χάσετε την πρόσβαση στον server μέχρι να την ξεκινήσετε από την κονσόλα του Oracle Cloud."
            End If
            If Not Confirm(msg, isSsh) Then Return
        End If

        UseWaitCursor = True
        Try
            Dim res = Await session.RunAsync(Services.ActionCommand(action, unit), TimeSpan.FromSeconds(60), Host.Token)
            If res.ExitCode <> 0 Then
                Dim msg = (res.Output & " " & res.Error).Trim()
                If msg.Contains("password is required", StringComparison.OrdinalIgnoreCase) OrElse msg.Contains("a terminal is required", StringComparison.OrdinalIgnoreCase) Then
                    msg = "Ο χρήστης χρειάζεται sudo χωρίς κωδικό για να ελέγχει υπηρεσίες." & Environment.NewLine & msg
                End If
                ShowWarning($"Η {verb} απέτυχε:{Environment.NewLine}{msg}")
            End If
        Catch ex As OperationCanceledException
        Catch ex As Exception
            ShowWarning(Host.Friendly(ex))
        Finally
            UseWaitCursor = False
        End Try
        Await RefreshAsync()
    End Function

    Private Async Function LogsAsync() As Task
        Dim unit = SelectedUnit()
        Dim session = Host.Session
        If unit Is Nothing OrElse session Is Nothing Then Return
        UseWaitCursor = True
        Try
            Dim res = Await session.RunAsync(Services.LogsCommand(unit, 300), TimeSpan.FromSeconds(30), Host.Token)
            Using f As New LogForm("Logs · " & unit, res.Output)
                f.ShowDialog(FindForm())
            End Using
        Catch ex As OperationCanceledException
        Catch ex As Exception
            ShowWarning(Host.Friendly(ex))
        Finally
            UseWaitCursor = False
        End Try
    End Function

End Class
