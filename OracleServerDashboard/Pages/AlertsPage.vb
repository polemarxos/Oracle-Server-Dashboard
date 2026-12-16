Option Strict On
Option Explicit On

Imports OracleServerDashboard.Core

Public Class AlertsPage
    Inherits PageBase

    Private ReadOnly lv As New ListView()
    Private ReadOnly btnClear As Button = MakeButton("Καθαρισμός", ButtonKind.Ghost, IcoDelete)

    ''' <summary>Raised when the number of unread problems changes (for the badge in the menu).</summary>
    Public Event UnreadChanged(count As Integer)
    Private _unread As Integer

    Public Sub New(host As IHost)
        MyBase.New(host, "Ειδοποιήσεις", "Τι συνέβη όσο παρακολουθούσατε. Κρατιούνται μόνο στη μνήμη, μέχρι να κλείσει η εφαρμογή.")
        Dim left As FlowLayoutPanel = Nothing, right As FlowLayoutPanel = Nothing
        Dim bar = Toolbar(left, right)
        btnClear.Margin = Padding.Empty
        right.Controls.Add(btnClear)
        left.Controls.Add(New Label() With {.Text = "Οι νεότερες πρώτα", .AutoSize = True, .ForeColor = Theme.Muted, .Margin = New Padding(0, 6, 0, 0), .BackColor = Theme.Surface})

        Theme.StyleList(lv)
        lv.Dock = DockStyle.Fill
        lv.Columns.Add("Ώρα", 130)
        lv.Columns.Add("Θέμα", 260)
        lv.Columns.Add("Λεπτομέρειες", 460)

        Dim card As New Card() With {.Dock = DockStyle.Fill}
        card.Controls.Add(lv)
        card.Controls.Add(bar)
        Body.Controls.Add(card)
        AddHandler btnClear.Click, Sub()
                                       lv.Items.Clear()
                                       SetUnread(0)
                                   End Sub
    End Sub

    Public Overrides Sub OnShown()
        SetUnread(0)
    End Sub

    Public Sub Add(ev As AlertEvent)
        Dim it As New ListViewItem({DateTime.Now.ToString("dd/MM HH:mm:ss"), ev.Title, ev.Message}) With {
            .ForeColor = If(ev.IsProblem, Theme.Danger, Theme.Success)}
        lv.Items.Insert(0, it)
        While lv.Items.Count > 500
            lv.Items.RemoveAt(lv.Items.Count - 1)
        End While
        If ev.IsProblem AndAlso Not Visible Then SetUnread(_unread + 1)
    End Sub

    Private Sub SetUnread(n As Integer)
        If n = _unread Then Return
        _unread = n
        RaiseEvent UnreadChanged(n)
    End Sub

End Class
