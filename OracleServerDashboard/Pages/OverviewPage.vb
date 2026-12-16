Option Strict On
Option Explicit On

Imports OracleServerDashboard.Core

Public Class OverviewPage
    Inherits PageBase

    Private ReadOnly lblHost As New Label() With {.AutoSize = True, .Font = Theme.TitleFont, .ForeColor = Theme.Text, .Text = "Δεν υπάρχει σύνδεση"}
    Private ReadOnly lblSystem As New Label() With {.AutoSize = True, .ForeColor = Theme.Muted, .Text = "Επιλέξτε server και πατήστε Σύνδεση.", .Margin = New Padding(0, 4, 0, 0)}
    Private ReadOnly lblDesktop As New Label() With {.AutoSize = True, .ForeColor = Theme.Muted, .Margin = New Padding(0, 4, 0, 0)}
    Private ReadOnly tileCpu As New MetricTile("CPU")
    Private ReadOnly tileRam As New MetricTile("Μνήμη")
    Private ReadOnly tileDisk As New MetricTile("Δίσκος")
    Private ReadOnly tileLoad As New MetricTile("Φορτίο") With {.GraphMax = 0}
    Private ReadOnly tileRx As New MetricTile("Λήψη") With {.GraphMax = 0}
    Private ReadOnly tileTx As New MetricTile("Αποστολή") With {.GraphMax = 0}
    Private ReadOnly lvDisks As New ListView()

    Public Sub New(host As IHost)
        MyBase.New(host, "Επισκόπηση", "Η κατάσταση του server σε πραγματικό χρόνο.")

        Dim info As New Card() With {.Dock = DockStyle.Top, .AutoSize = True, .Padding = New Padding(16, 12, 16, 12)}
        Dim infoFlow As New FlowLayoutPanel() With {.Dock = DockStyle.Fill, .AutoSize = True, .FlowDirection = FlowDirection.TopDown, .WrapContents = False, .BackColor = Theme.Surface}
        infoFlow.Controls.AddRange({lblHost, lblSystem, lblDesktop})
        info.Controls.Add(infoFlow)

        Dim grid As New TableLayoutPanel() With {.Dock = DockStyle.Top, .AutoSize = True, .ColumnCount = 3, .RowCount = 2, .BackColor = Theme.Back,
                                                 .Margin = Padding.Empty, .Padding = New Padding(0, 12, 0, 0)}
        For i = 1 To 3
            grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 33.33F))
        Next
        grid.RowStyles.Add(New RowStyle(SizeType.AutoSize))
        grid.RowStyles.Add(New RowStyle(SizeType.AutoSize))
        Dim tiles = {tileCpu, tileRam, tileDisk, tileLoad, tileRx, tileTx}
        For i = 0 To tiles.Length - 1
            tiles(i).Dock = DockStyle.Fill
            tiles(i).Height = 132
            ' last column gets no right gap so the cards line up with the info card
            tiles(i).Margin = New Padding(0, 0, If(i Mod 3 = 2, 0, 12), 12)
            grid.Controls.Add(tiles(i))
        Next

        Theme.StyleList(lvDisks)
        lvDisks.HeaderStyle = ColumnHeaderStyle.Nonclickable
        lvDisks.Dock = DockStyle.Fill
        lvDisks.Columns.Add("Σημείο", 200)
        lvDisks.Columns.Add("Συσκευή", 170)
        lvDisks.Columns.Add("Μέγεθος", 100, HorizontalAlignment.Right)
        lvDisks.Columns.Add("Σε χρήση", 100, HorizontalAlignment.Right)
        lvDisks.Columns.Add("Ελεύθερα", 100, HorizontalAlignment.Right)
        lvDisks.Columns.Add("%", 60, HorizontalAlignment.Right)
        Dim disks As New Card() With {.Dock = DockStyle.Fill}
        disks.Controls.Add(lvDisks)
        disks.Controls.Add(New Label() With {.Text = "Δίσκοι", .Font = Theme.UiFontBold, .Dock = DockStyle.Top, .Height = 26, .ForeColor = Theme.Text})

        Body.Controls.Add(disks)
        Body.Controls.Add(grid)
        Body.Controls.Add(info)
    End Sub

    Public Overrides Sub OnConnectionChanged()
        For Each t In {tileCpu, tileRam, tileDisk, tileLoad, tileRx, tileTx}
            t.Clear()
        Next
        lvDisks.Items.Clear()
        lblDesktop.Text = ""
        If Host.Session Is Nothing Then
            lblHost.Text = "Δεν υπάρχει σύνδεση"
            lblSystem.Text = "Επιλέξτε server και πατήστε Σύνδεση."
        Else
            lblHost.Text = Host.Profile.Name
            lblSystem.Text = $"Σύνδεση στο {Host.Profile.User}@{Host.Profile.Host}…"
        End If
    End Sub

    Public Sub ShowOffline(reason As String)
        tileCpu.SetValue("—", "Χωρίς απάντηση", 2)
        lblSystem.Text = reason
    End Sub

    Public Sub ShowDesktop(d As DesktopInfo)
        If d Is Nothing Then
            lblDesktop.Text = ""
            Return
        End If
        lblDesktop.Text = d.Summary()
        lblDesktop.ForeColor = If(d.ExposedToNetwork, Theme.Danger, Theme.Muted)
    End Sub

    Public Sub ShowSnapshot(p As ServerProfile, s As Snapshot, r As Rates)
        lblHost.Text = $"{p.Name}  ·  {s.Hostname}"
        lblSystem.Text = $"{s.OsName}   ·   πυρήνας {s.Kernel}   ·   {s.CpuCores} πυρήνες   ·   σε λειτουργία {Fmt.Uptime(s.UptimeSeconds)}"

        If r IsNot Nothing Then
            tileCpu.SetValue(Fmt.Percent(r.CpuPercent), $"{s.CpuCores} πυρήνες", Level(r.CpuPercent, p.CpuAlertPercent))
            tileCpu.AddPoint(r.CpuPercent)
            tileRx.SetValue(Fmt.Speed(r.RxBytesPerSec), "σύνολο " & Fmt.Bytes(s.NetRxBytes), 0)
            tileRx.AddPoint(r.RxBytesPerSec)
            tileTx.SetValue(Fmt.Speed(r.TxBytesPerSec), "σύνολο " & Fmt.Bytes(s.NetTxBytes), 0)
            tileTx.AddPoint(r.TxBytesPerSec)
        Else
            tileCpu.SetValue("…", "μέτρηση", 0)
            tileRx.SetValue("…", "μέτρηση", 0)
            tileTx.SetValue("…", "μέτρηση", 0)
        End If

        Dim usedKb = s.MemTotalKb - s.MemAvailableKb
        Dim swapTxt = If(s.SwapTotalKb > 0, $" · swap {Fmt.Percent(s.SwapPercent)}", "")
        tileRam.SetValue(Fmt.Percent(s.RamPercent), $"{Fmt.Bytes(usedKb * 1024.0)} από {Fmt.Bytes(s.MemTotalKb * 1024.0)}{swapTxt}", Level(s.RamPercent, p.RamAlertPercent))
        tileRam.AddPoint(s.RamPercent)

        Dim worst = s.Disks.OrderByDescending(Function(d) d.UsedPercent).FirstOrDefault()
        If worst IsNot Nothing Then
            tileDisk.SetValue(Fmt.Percent(worst.UsedPercent), $"{worst.Mount} · ελεύθερα {Fmt.Bytes(worst.AvailBytes)}", Level(worst.UsedPercent, p.DiskAlertPercent))
            tileDisk.AddPoint(worst.UsedPercent)
        End If

        Dim cores = Math.Max(1, s.CpuCores)
        tileLoad.SetValue(s.Load1.ToString("0.00"), $"5 λεπ. {s.Load5:0.00} · 15 λεπ. {s.Load15:0.00}",
                          If(s.Load1 >= cores * 1.5, 2, If(s.Load1 >= cores, 1, 0)))
        tileLoad.AddPoint(s.Load1)

        lvDisks.BeginUpdate()
        lvDisks.Items.Clear()
        For Each d In s.Disks
            Dim it As New ListViewItem({d.Mount, d.Device, Fmt.Bytes(d.SizeBytes), Fmt.Bytes(d.UsedBytes), Fmt.Bytes(d.AvailBytes), Fmt.Percent(d.UsedPercent)})
            If d.UsedPercent >= p.DiskAlertPercent Then it.ForeColor = Theme.Danger
            lvDisks.Items.Add(it)
        Next
        lvDisks.EndUpdate()
    End Sub

    Private Shared Function Level(value As Double, limit As Integer) As Integer
        If value >= limit Then Return 2
        If value >= limit - 10 Then Return 1
        Return 0
    End Function

End Class
