Option Strict On
Option Explicit On

Imports OracleServerDashboard.Core

''' <summary>Add or edit a server.</summary>
Public Class ProfileForm
    Inherits Form

    Private ReadOnly _p As ServerProfile
    Private ReadOnly txtName As New TextBox()
    Private ReadOnly txtHost As New TextBox()
    Private ReadOnly numPort As New NumericUpDown() With {.Minimum = 1, .Maximum = 65535}
    Private ReadOnly txtUser As New TextBox()
    Private ReadOnly cboAuth As New ComboBox() With {.DropDownStyle = ComboBoxStyle.DropDownList}
    Private ReadOnly txtKey As New TextBox()
    Private ReadOnly btnBrowse As Button = MakeButton("Αναζήτηση…", ButtonKind.Secondary)
    Private ReadOnly lblSecret As New Label() With {.AutoSize = True, .Anchor = AnchorStyles.Left}
    Private ReadOnly txtSecret As New TextBox() With {.UseSystemPasswordChar = True}
    Private ReadOnly chkClearSecret As New CheckBox() With {.Text = "Σβήσε τον αποθηκευμένο", .AutoSize = True}
    Private ReadOnly numPoll As New NumericUpDown() With {.Minimum = 2, .Maximum = 600}
    Private ReadOnly numCpu As New NumericUpDown() With {.Minimum = 10, .Maximum = 100}
    Private ReadOnly numRam As New NumericUpDown() With {.Minimum = 10, .Maximum = 100}
    Private ReadOnly numDisk As New NumericUpDown() With {.Minimum = 10, .Maximum = 100}
    Private ReadOnly chkOffline As New CheckBox() With {.Text = "Ειδοποίηση όταν ο server δεν απαντά", .AutoSize = True}
    Private ReadOnly chkFailed As New CheckBox() With {.Text = "Ειδοποίηση όταν μια υπηρεσία αποτύχει (failed)", .AutoSize = True}
    Private ReadOnly lblFp As New Label() With {.AutoSize = True, .MaximumSize = New Size(420, 0)}
    Private ReadOnly btnForgetFp As Button = MakeButton("Ξέχνα το κλειδί του server", ButtonKind.Secondary)

    Public Sub New(profile As ServerProfile, isNew As Boolean)
        _p = profile
        Text = If(isNew, "Νέος server", "Ρυθμίσεις server")
        Icon = Program.AppIcon()
        FormBorderStyle = FormBorderStyle.FixedDialog
        MaximizeBox = False : MinimizeBox = False
        StartPosition = FormStartPosition.CenterParent
        AutoScaleDimensions = New SizeF(96.0F, 96.0F)
        AutoScaleMode = AutoScaleMode.Dpi
        Font = Theme.UiFont
        BackColor = Theme.Surface
        AutoSize = True
        AutoSizeMode = AutoSizeMode.GrowAndShrink
        Padding = New Padding(0, 0, 12, 12)

        Dim t As New TableLayoutPanel() With {.ColumnCount = 2, .AutoSize = True, .AutoSizeMode = AutoSizeMode.GrowAndShrink, .Location = New Point(12, 12)}
        t.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
        t.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 430))

        cboAuth.Items.AddRange({"Κλειδί SSH (προτείνεται)", "Κωδικός"})
        For Each c In New Control() {txtName, txtHost, txtUser, cboAuth, txtSecret}
            c.Dock = DockStyle.Fill
        Next
        numPort.Width = 90 : numPoll.Width = 90 : numCpu.Width = 90 : numRam.Width = 90 : numDisk.Width = 90

        Dim keyRow As New TableLayoutPanel() With {.ColumnCount = 2, .Dock = DockStyle.Fill, .AutoSize = True, .Margin = Padding.Empty}
        keyRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        keyRow.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
        txtKey.Dock = DockStyle.Fill
        keyRow.Controls.Add(txtKey, 0, 0)
        keyRow.Controls.Add(btnBrowse, 1, 0)

        AddRow(t, "Όνομα", txtName)
        AddRow(t, "Διεύθυνση (IP ή host)", txtHost)
        AddRow(t, "Θύρα SSH", numPort)
        AddRow(t, "Χρήστης", txtUser)
        AddRow(t, "Σύνδεση με", cboAuth)
        AddRow(t, "Αρχείο κλειδιού", keyRow)
        t.Controls.Add(lblSecret) : t.Controls.Add(txtSecret)
        AddRow(t, "", chkClearSecret)
        AddRow(t, "Ανανέωση κάθε (δευτ.)", numPoll)
        AddRow(t, "Όριο CPU %", numCpu)
        AddRow(t, "Όριο RAM %", numRam)
        AddRow(t, "Όριο δίσκου %", numDisk)
        AddRow(t, "", chkOffline)
        AddRow(t, "", chkFailed)
        AddRow(t, "Κλειδί server", lblFp)
        AddRow(t, "", btnForgetFp)

        Dim ok = MakeButton("Αποθήκευση", ButtonKind.Primary)
        Dim cancel = MakeButton("Άκυρο", ButtonKind.Secondary)
        cancel.DialogResult = DialogResult.Cancel
        cancel.Margin = Padding.Empty
        Dim buttons As New FlowLayoutPanel() With {.FlowDirection = FlowDirection.RightToLeft, .AutoSize = True, .Dock = DockStyle.Fill, .Margin = New Padding(0, 10, 0, 0)}
        buttons.Controls.Add(cancel) : buttons.Controls.Add(ok)
        t.Controls.Add(New Label()) : t.Controls.Add(buttons)
        Controls.Add(t)
        AcceptButton = ok : CancelButton = cancel

        ' Load values
        txtName.Text = profile.Name
        txtHost.Text = profile.Host
        numPort.Value = Math.Max(1, Math.Min(65535, profile.Port))
        txtUser.Text = profile.User
        cboAuth.SelectedIndex = CInt(profile.Auth)
        txtKey.Text = profile.KeyPath
        numPoll.Value = Math.Max(2, Math.Min(600, profile.PollSeconds))
        numCpu.Value = Clamp(profile.CpuAlertPercent) : numRam.Value = Clamp(profile.RamAlertPercent) : numDisk.Value = Clamp(profile.DiskAlertPercent)
        chkOffline.Checked = profile.AlertWhenOffline
        chkFailed.Checked = profile.AlertOnFailedServices
        chkClearSecret.Visible = profile.ProtectedSecret.Length > 0
        txtSecret.PlaceholderText = If(profile.ProtectedSecret.Length > 0, "αποθηκευμένο — αφήστε κενό για να μείνει", "")
        ShowFingerprint()

        AddHandler cboAuth.SelectedIndexChanged, Sub() UpdateAuthUi()
        AddHandler btnBrowse.Click, Sub() BrowseKey()
        AddHandler btnForgetFp.Click,
            Sub()
                _p.HostKeySha256 = ""
                _p.HostKeyAlgorithm = ""
                _p.HostKeyBase64 = ""
                ShowFingerprint()
            End Sub
        AddHandler ok.Click, Sub() SaveAndClose()
        UpdateAuthUi()
    End Sub

    Private Shared Function Clamp(v As Integer) As Decimal
        Return Math.Max(10, Math.Min(100, v))
    End Function

    Private Shared Sub AddRow(t As TableLayoutPanel, label As String, c As Control)
        t.Controls.Add(New Label() With {.Text = label, .AutoSize = True, .Anchor = AnchorStyles.Left, .Margin = New Padding(0, 6, 10, 6)})
        t.Controls.Add(c)
    End Sub

    Private Sub ShowFingerprint()
        lblFp.Text = If(String.IsNullOrEmpty(_p.HostKeySha256),
                        "Δεν έχει αποθηκευτεί ακόμα. Θα σας ζητηθεί επιβεβαίωση στην πρώτη σύνδεση.",
                        "SHA256:" & _p.HostKeySha256)
        btnForgetFp.Enabled = Not String.IsNullOrEmpty(_p.HostKeySha256)
    End Sub

    Private Sub UpdateAuthUi()
        Dim isKey = cboAuth.SelectedIndex = 0
        txtKey.Enabled = isKey : btnBrowse.Enabled = isKey
        lblSecret.Text = If(isKey, "Passphrase κλειδιού (αν έχει)", "Κωδικός")
    End Sub

    Private Sub BrowseKey()
        Using d As New OpenFileDialog() With {
            .Title = "Επιλογή ιδιωτικού κλειδιού SSH",
            .Filter = "Κλειδιά SSH|*.key;*.pem;id_*;*.ppk;*|Όλα τα αρχεία|*.*",
            .InitialDirectory = IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh")}
            If d.ShowDialog(Me) = DialogResult.OK Then txtKey.Text = d.FileName
        End Using
    End Sub

    Private Sub SaveAndClose()
        Dim host = txtHost.Text.Trim()
        If host.Length = 0 Then
            Warn("Γράψτε τη διεύθυνση του server.", txtHost) : Return
        End If
        If txtUser.Text.Trim().Length = 0 Then
            Warn("Γράψτε τον χρήστη (π.χ. ubuntu ή opc στο Oracle).", txtUser) : Return
        End If
        If cboAuth.SelectedIndex = 0 Then
            If Not IO.File.Exists(txtKey.Text.Trim()) Then
                Warn("Δεν βρέθηκε το αρχείο κλειδιού.", txtKey) : Return
            End If
            If txtKey.Text.Trim().EndsWith(".ppk", StringComparison.OrdinalIgnoreCase) Then
                Warn("Τα κλειδιά PuTTY (.ppk) δεν υποστηρίζονται. Μετατρέψτε το σε OpenSSH με το PuTTYgen (Conversions → Export OpenSSH key).", txtKey) : Return
            End If
        ElseIf txtSecret.Text.Length = 0 AndAlso (_p.ProtectedSecret.Length = 0 OrElse chkClearSecret.Checked) Then
            Warn("Γράψτε τον κωδικό.", txtSecret) : Return
        End If

        ' A different host means a different server key.
        If Not String.Equals(_p.Host, host, StringComparison.OrdinalIgnoreCase) OrElse _p.Port <> CInt(numPort.Value) Then
            _p.HostKeySha256 = ""
            _p.HostKeyAlgorithm = ""
            _p.HostKeyBase64 = ""
        End If

        _p.Name = If(txtName.Text.Trim().Length > 0, txtName.Text.Trim(), host)
        _p.Host = host
        _p.Port = CInt(numPort.Value)
        _p.User = txtUser.Text.Trim()
        _p.Auth = CType(cboAuth.SelectedIndex, AuthMode)
        _p.KeyPath = txtKey.Text.Trim()
        If chkClearSecret.Checked Then _p.ProtectedSecret = ""
        If txtSecret.Text.Length > 0 Then _p.ProtectedSecret = Secret.Protect(txtSecret.Text)
        _p.PollSeconds = CInt(numPoll.Value)
        _p.CpuAlertPercent = CInt(numCpu.Value)
        _p.RamAlertPercent = CInt(numRam.Value)
        _p.DiskAlertPercent = CInt(numDisk.Value)
        _p.AlertWhenOffline = chkOffline.Checked
        _p.AlertOnFailedServices = chkFailed.Checked
        DialogResult = DialogResult.OK
        Close()
    End Sub

    Private Sub Warn(msg As String, focus As Control)
        MessageBox.Show(Me, msg, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
        focus.Focus()
    End Sub

End Class
