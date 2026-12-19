Option Strict On
Option Explicit On

Imports OracleServerDashboard.Core

''' <summary>What the server is made of: processor, memory, disks, network, and the Oracle Cloud shape.</summary>
Public Class HardwarePage
    Inherits PageBase

    Private _loaded As Boolean
    Private ReadOnly specs As New TableLayoutPanel() With {.Dock = DockStyle.Top, .AutoSize = True, .ColumnCount = 4, .BackColor = Theme.Surface}
    Private ReadOnly lvDisks As New ListView()
    Private ReadOnly lvNet As New ListView()
    Private ReadOnly btnRefresh As Button = IconButton(IcoRefresh, "Ανανέωση")
    Private ReadOnly lblEmpty As New Label() With {.AutoSize = True, .ForeColor = Theme.Muted, .Text = "Δεν υπάρχει σύνδεση.", .BackColor = Theme.Surface}

    Public Sub New(host As IHost)
        MyBase.New(host, "Υλικό", "Επεξεργαστής, μνήμη, δίσκοι και δίκτυο του server.")

        specs.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
        specs.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50))
        specs.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
        specs.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50))
        Dim head As New TableLayoutPanel() With {.Dock = DockStyle.Top, .AutoSize = True, .ColumnCount = 2, .BackColor = Theme.Surface, .Padding = New Padding(0, 0, 0, 8)}
        head.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        head.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
        head.Controls.Add(New Label() With {.Text = "Σύστημα", .Font = Theme.UiFontBold, .AutoSize = True, .ForeColor = Theme.Text, .Margin = New Padding(0, 6, 0, 0)}, 0, 0)
        btnRefresh.Margin = Padding.Empty
        head.Controls.Add(btnRefresh, 1, 0)
        Dim sysCard As New Card() With {.Dock = DockStyle.Top, .AutoSize = True}
        sysCard.Controls.Add(specs)
        sysCard.Controls.Add(lblEmpty)
        sysCard.Controls.Add(head)

        Theme.StyleList(lvDisks)
        lvDisks.Dock = DockStyle.Fill
        lvDisks.HeaderStyle = ColumnHeaderStyle.Nonclickable
        lvDisks.Columns.Add("Δίσκος", 70)
        lvDisks.Columns.Add("Είδος", 120)
        lvDisks.Columns.Add("Μοντέλο", 120)
        lvDisks.Columns.Add("Μέγεθος", 80, HorizontalAlignment.Right)
        Theme.StyleList(lvNet)
        lvNet.Dock = DockStyle.Fill
        lvNet.HeaderStyle = ColumnHeaderStyle.Nonclickable
        lvNet.Columns.Add("Κάρτα", 80)
        lvNet.Columns.Add("Κατάσταση", 75)
        lvNet.Columns.Add("Διευθύνσεις", 150)
        lvNet.Columns.Add("Ταχύτητα", 75, HorizontalAlignment.Right)
        lvNet.Columns.Add("MAC", 120)

        Dim bottom As New TableLayoutPanel() With {.Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1, .BackColor = Theme.Back, .Padding = New Padding(0, 12, 0, 0)}
        bottom.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 45))
        bottom.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 55))
        bottom.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        bottom.Controls.Add(ListCard("Δίσκοι", lvDisks, New Padding(0, 0, 6, 0)), 0, 0)
        bottom.Controls.Add(ListCard("Δίκτυο", lvNet, New Padding(6, 0, 0, 0)), 1, 0)

        Body.Controls.Add(bottom)
        Body.Controls.Add(sysCard)
        AddHandler btnRefresh.Click, Async Sub() Await LoadAsync()
        btnRefresh.Enabled = False
    End Sub

    Private Shared Function ListCard(title As String, lv As ListView, margin As Padding) As Card
        Dim c As New Card() With {.Dock = DockStyle.Fill, .Margin = margin}
        c.Controls.Add(lv)
        c.Controls.Add(New Label() With {.Text = title, .Font = Theme.UiFontBold, .Dock = DockStyle.Top, .Height = 26, .ForeColor = Theme.Text})
        Return c
    End Function

    Public Overrides Sub OnConnectionChanged()
        _loaded = False
        specs.Controls.Clear()
        lvDisks.Items.Clear()
        lvNet.Items.Clear()
        lblEmpty.Text = If(Connected(), "Φόρτωση…", "Δεν υπάρχει σύνδεση.")
        lblEmpty.Visible = True
        btnRefresh.Enabled = Connected()
    End Sub

    Public Overrides Async Sub OnShown()
        If Connected() AndAlso Not _loaded Then Await LoadAsync()
    End Sub

    Private Async Function LoadAsync() As Task
        Dim session = Host.Session
        If session Is Nothing Then Return
        btnRefresh.Enabled = False
        lblEmpty.Text = "Φόρτωση…"
        lblEmpty.Visible = specs.Controls.Count = 0
        Try
            Dim res = Await session.RunAsync(Hardware.Command, TimeSpan.FromSeconds(20), Host.Token)
            If session IsNot Host.Session Then Return
            ShowInfo(Hardware.Parse(res.Output))
            _loaded = True
        Catch ex As OperationCanceledException
        Catch ex As Exception
            lblEmpty.Text = "Δεν φορτώθηκαν τα στοιχεία: " & Host.Friendly(ex)
            lblEmpty.Visible = True
        Finally
            btnRefresh.Enabled = Host.Session IsNot Nothing
        End Try
    End Function

    Private Sub ShowInfo(h As HardwareInfo)
        Dim rows As New List(Of (Key As String, Value As String))
        If h.IsOracleCloud Then
            Dim kind = Hardware.DescribeShape(h.OciShape)
            rows.Add(("Τύπος VM", "Oracle Cloud · " & h.OciShape & If(kind.Length > 0, " (" & kind & ")", "")))
            Dim cfg As New List(Of String)
            If h.OciOcpus > 0 Then cfg.Add(Hardware.FormatNumber(h.OciOcpus) & " OCPU")
            If h.OciMemoryGb > 0 Then cfg.Add(Hardware.FormatNumber(h.OciMemoryGb) & " GB μνήμη")
            If h.OciBandwidthGbps > 0 Then cfg.Add(Hardware.FormatNumber(h.OciBandwidthGbps) & " Gbps δίκτυο")
            If cfg.Count > 0 Then rows.Add(("Ρύθμιση", String.Join(" · ", cfg)))
            If h.OciRegion.Length > 0 Then rows.Add(("Περιοχή", h.OciRegion & If(h.OciAvailabilityDomain.Length > 0, " · " & ShortAd(h.OciAvailabilityDomain), "")))
            Dim created As DateTimeOffset
            If DateTimeOffset.TryParse(h.OciCreated, created) Then rows.Add(("Δημιουργήθηκε", created.LocalDateTime.ToString("dd/MM/yyyy")))
        End If

        rows.Add(("Επεξεργαστής", h.CpuModel & If(h.CpuValue("Vendor ID").Length > 0 AndAlso h.CpuValue("Vendor ID") <> h.CpuModel, " · " & h.CpuValue("Vendor ID"), "")))
        rows.Add(("Αρχιτεκτονική", h.CpuValue("Architecture")))
        Dim perCore = h.CpuValue("Thread(s) per core")
        rows.Add(("Πυρήνες / νήματα", $"{h.Threads} νήματα" & If(perCore.Length > 0 AndAlso perCore <> "1", $" ({perCore} ανά πυρήνα)", "")))
        Dim maxMhz = h.CpuValue("CPU max MHz")
        Dim mhz As Double
        If Double.TryParse(maxMhz, Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture, mhz) AndAlso mhz > 0 Then
            rows.Add(("Συχνότητα", (mhz / 1000).ToString("0.0#") & " GHz (μέγιστη)"))
        End If
        Dim caches = {"L1d cache", "L2 cache", "L3 cache"}.Select(Function(k) (k, h.CpuValue(k))).Where(Function(x) x.Item2.Length > 0).
                     Select(Function(x) x.k.Replace(" cache", "") & " " & x.Item2.Split("("c)(0).Trim()).ToList()
        If caches.Count > 0 Then rows.Add(("Cache", String.Join(" · ", caches)))
        rows.Add(("Μνήμη RAM", Fmt.Bytes(h.MemTotalKb * 1024.0)))
        rows.Add(("Swap", If(h.SwapTotalKb > 0, Fmt.Bytes(h.SwapTotalKb * 1024.0), "χωρίς swap")))
        Dim platform = String.Join(" ", {Dmi(h, "sys_vendor"), Dmi(h, "product_name")}.Where(Function(s) s.Length > 0))
        If platform.Length > 0 Then rows.Add(("Πλατφόρμα", platform))
        Dim virt = If(h.Virtualization.Length > 0 AndAlso h.Virtualization <> "none", h.Virtualization.ToUpperInvariant(), If(h.CpuValue("Hypervisor vendor"), ""))
        rows.Add(("Εικονικοποίηση", If(virt.Length > 0, virt & " (εικονική μηχανή)", "φυσικός server")))
        Dim bios = String.Join(" ", {Dmi(h, "bios_vendor"), Dmi(h, "bios_version")}.Where(Function(s) s.Length > 0))
        If bios.Length > 0 Then rows.Add(("BIOS", bios))
        rows.Add(("Κάρτα γραφικών", If(h.Gpus.Count > 0, String.Join(" · ", h.Gpus.Select(AddressOf ShortGpu)), "καμία")))

        specs.SuspendLayout()
        specs.Controls.Clear()
        specs.RowStyles.Clear()
        Dim half = (rows.Count + 1) \ 2
        specs.RowCount = half
        For i = 0 To rows.Count - 1
            Dim col = If(i < half, 0, 2)
            Dim row = If(i < half, i, i - half)
            specs.Controls.Add(New Label() With {.Text = rows(i).Key, .AutoSize = True, .ForeColor = Theme.Muted, .Margin = New Padding(0, 3, 14, 3)}, col, row)
            specs.Controls.Add(New Label() With {.Text = If(rows(i).Value.Length > 0, rows(i).Value, "—"), .AutoSize = True, .ForeColor = Theme.Text,
                                                 .Margin = New Padding(0, 3, 24, 3), .MaximumSize = New Size(380, 0), .UseMnemonic = False}, col + 1, row)
        Next
        specs.ResumeLayout()
        lblEmpty.Visible = False

        lvDisks.BeginUpdate()
        lvDisks.Items.Clear()
        For Each d In h.Disks
            lvDisks.Items.Add(New ListViewItem({d.Name, d.Kind, If(d.Model.Length > 0, d.Model, "—"), Fmt.Bytes(d.SizeBytes)}))
        Next
        lvDisks.EndUpdate()

        lvNet.BeginUpdate()
        lvNet.Items.Clear()
        For Each n In h.Network
            Dim it As New ListViewItem({n.Name, If(n.State = "UP", "Ενεργή", If(n.State = "DOWN", "Ανενεργή", n.State)),
                                        If(n.Addresses.Count > 0, String.Join(", ", n.Addresses), "—"),
                                        If(n.SpeedMbps >= 1000, (n.SpeedMbps / 1000).ToString("0.#") & " Gbps", If(n.SpeedMbps > 0, n.SpeedMbps & " Mbps", "—")),
                                        If(n.Mac.Length > 0, n.Mac, "—")})
            If Hardware.IsVirtualIf(n.Name) OrElse n.State <> "UP" Then it.ForeColor = Theme.Muted
            lvNet.Items.Add(it)
        Next
        lvNet.EndUpdate()
    End Sub

    Private Shared Function Dmi(h As HardwareInfo, key As String) As String
        Dim v As String = Nothing
        Return If(h.Dmi.TryGetValue(key, v), v, "")
    End Function

    ''' <summary>"abcd:EU-FRANKFURT-1-AD-1" → "AD-1".</summary>
    Private Shared Function ShortAd(ad As String) As String
        Dim i = ad.LastIndexOf("-AD-", StringComparison.OrdinalIgnoreCase)
        Return If(i >= 0, ad.Substring(i + 1), ad)
    End Function

    ''' <summary>"00:02.0 VGA compatible controller: Red Hat, Inc. Virtio GPU" → "Red Hat, Inc. Virtio GPU".</summary>
    Private Shared Function ShortGpu(line As String) As String
        Dim i = line.IndexOf(": ", StringComparison.Ordinal)
        Return If(i >= 0, line.Substring(i + 2), line)
    End Function

End Class
