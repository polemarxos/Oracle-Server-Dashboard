Option Strict On
Option Explicit On

Imports OracleServerDashboard.Core

''' <summary>Base for the small dialogs: white, padded, OK/Cancel at the bottom right.</summary>
Public Class DialogBase
    Inherits Form

    Protected ReadOnly Content As New TableLayoutPanel() With {.AutoSize = True, .AutoSizeMode = AutoSizeMode.GrowAndShrink, .ColumnCount = 1, .Location = New Point(20, 18), .BackColor = Theme.Surface}
    Protected ReadOnly OkButton As Button
    Protected ReadOnly CancelBtn As Button

    Public Sub New(title As String, okText As String)
        Text = title
        Icon = Program.AppIcon()
        AutoScaleDimensions = New SizeF(96.0F, 96.0F)
        AutoScaleMode = AutoScaleMode.Dpi
        Font = Theme.UiFont
        BackColor = Theme.Surface
        FormBorderStyle = FormBorderStyle.FixedDialog
        MaximizeBox = False : MinimizeBox = False : ShowInTaskbar = False
        StartPosition = FormStartPosition.CenterParent
        AutoSize = True
        AutoSizeMode = AutoSizeMode.GrowAndShrink
        Padding = New Padding(0, 0, 20, 18)

        OkButton = MakeButton(okText, ButtonKind.Primary)
        CancelBtn = MakeButton("Άκυρο", ButtonKind.Secondary)
        CancelBtn.DialogResult = DialogResult.Cancel
        CancelBtn.Margin = Padding.Empty
        AddHandler OkButton.Click, Sub()
                                       If ValidateAndApply() Then
                                           DialogResult = DialogResult.OK
                                           Close()
                                       End If
                                   End Sub
        Controls.Add(Content)
        AcceptButton = OkButton
        CancelButton = CancelBtn
    End Sub

    ''' <summary>Adds the OK/Cancel row. Call last.</summary>
    Protected Sub AddButtons()
        Dim row As New FlowLayoutPanel() With {.AutoSize = True, .FlowDirection = FlowDirection.RightToLeft, .Dock = DockStyle.Fill, .Margin = New Padding(0, 16, 0, 0), .BackColor = Theme.Surface}
        row.Controls.Add(CancelBtn)
        row.Controls.Add(OkButton)
        Content.Controls.Add(row)
    End Sub

    Protected Function AddLabel(text As String, Optional muted As Boolean = False, Optional maxWidth As Integer = 440) As Label
        Dim l As New Label() With {.Text = text, .AutoSize = True, .MaximumSize = New Size(maxWidth, 0),
                                   .ForeColor = If(muted, Theme.Muted, Theme.Text), .Margin = New Padding(0, 0, 0, 8)}
        Content.Controls.Add(l)
        Return l
    End Function

    Protected Overridable Function ValidateAndApply() As Boolean
        Return True
    End Function

    Protected Sub Warn(message As String, focus As Control)
        MessageBox.Show(Me, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning)
        focus?.Focus()
    End Sub

End Class

''' <summary>Asks for one line of text.</summary>
Public Class InputDialog
    Inherits DialogBase

    Private ReadOnly _box As New TextBox() With {.Width = 440, .BorderStyle = BorderStyle.FixedSingle}

    Private Sub New(title As String, prompt As String, initial As String)
        MyBase.New(title, "OK")
        AddLabel(prompt)
        _box.Text = initial
        Content.Controls.Add(_box)
        AddButtons()
    End Sub

    Public Shared Function Ask(owner As IWin32Window, title As String, prompt As String, Optional initial As String = "") As String
        Using d As New InputDialog(title, prompt, initial)
            If d.ShowDialog(owner) <> DialogResult.OK Then Return Nothing
            Return d._box.Text
        End Using
    End Function

    Protected Overrides Function ValidateAndApply() As Boolean
        If _box.Text.Trim().Length = 0 Then
            Warn("Το πεδίο είναι κενό.", _box)
            Return False
        End If
        Return True
    End Function

End Class

''' <summary>Explains the desktop install and asks for the Linux password used to log in to it.</summary>
Public Class DesktopSetupForm
    Inherits DialogBase

    Private ReadOnly chkKeep As New CheckBox() With {.Text = "Ο χρήστης έχει ήδη κωδικό, κράτα τον", .AutoSize = True, .Margin = New Padding(0, 0, 0, 8)}
    Private ReadOnly txtPw As New TextBox() With {.Width = 300, .UseSystemPasswordChar = True, .BorderStyle = BorderStyle.FixedSingle, .Margin = New Padding(0, 0, 0, 6)}
    Private ReadOnly txtPw2 As New TextBox() With {.Width = 300, .UseSystemPasswordChar = True, .BorderStyle = BorderStyle.FixedSingle, .Margin = New Padding(0, 0, 0, 4), .PlaceholderText = "ξανά"}

    ''' <summary>The new password, or Nothing to keep the existing one.</summary>
    Public Property NewPassword As String

    Public Sub New(user As String)
        MyBase.New("Εγκατάσταση desktop", "Εγκατάσταση")
        Dim head = AddLabel("Εγκατάσταση γραφικού περιβάλλοντος στον server")
        head.Font = Theme.UiFontBold
        AddLabel("Θα εγκατασταθούν το XFCE (ελαφρύ desktop) και το xrdp. Θέλουν περίπου 1–1,5 GB στον δίσκο του server " &
                 "και 300–500 MB μνήμη όσο είστε συνδεδεμένοι. Η εγκατάσταση παίρνει μερικά λεπτά και φαίνεται ζωντανά στη σελίδα Εντολές.", True)
        AddLabel("Το xrdp θα ακούει μόνο μέσα στον server (127.0.0.1). Η σύνδεση γίνεται μέσα από το SSH, " &
                 "οπότε δεν ανοίγει καμία θύρα στο internet.", True)
        AddLabel($"Για να μπείτε στο desktop χρειάζεται κωδικός για τον χρήστη «{user}». " &
                 "Η σύνδεση SSH συνεχίζει να γίνεται μόνο με το κλειδί σας.", True)
        Content.Controls.Add(chkKeep)
        Dim l1 = AddLabel("Νέος κωδικός (τουλάχιστον 8 χαρακτήρες)")
        l1.Margin = New Padding(0, 4, 0, 4)
        Content.Controls.Add(txtPw)
        Content.Controls.Add(txtPw2)
        AddButtons()
        AddHandler chkKeep.CheckedChanged, Sub()
                                               txtPw.Enabled = Not chkKeep.Checked
                                               txtPw2.Enabled = Not chkKeep.Checked
                                           End Sub
    End Sub

    Protected Overrides Function ValidateAndApply() As Boolean
        If chkKeep.Checked Then
            NewPassword = Nothing
            Return True
        End If
        Dim err = Desktop.CheckPassword(txtPw.Text, txtPw2.Text)
        If err IsNot Nothing Then
            Warn(err, txtPw)
            Return False
        End If
        NewPassword = txtPw.Text
        Return True
    End Function

End Class

''' <summary>GitHub token for add-on updates from private repositories.</summary>
Public Class GitHubTokenForm
    Inherits DialogBase

    Private ReadOnly txt As New TextBox() With {.Width = 460, .UseSystemPasswordChar = True, .BorderStyle = BorderStyle.FixedSingle, .Margin = New Padding(0, 0, 0, 6)}
    Private ReadOnly chkClear As New CheckBox() With {.Text = "Σβήσιμο του αποθηκευμένου κλειδιού", .AutoSize = True}

    ''' <summary>The new token, or "" to delete it.</summary>
    Public Property Token As String = ""

    Public Sub New(hasToken As Boolean)
        MyBase.New("Κλειδί GitHub για πρόσθετα", "Αποθήκευση")
        Dim head = AddLabel("Κλειδί GitHub για ενημερώσεις από ιδιωτικά repos")
        head.Font = Theme.UiFontBold
        AddLabel("Χρειάζεται μόνο όταν ένα πρόσθετο ενημερώνεται από ιδιωτικό repo. Φτιάξτε ένα fine-grained token στο GitHub:" & Environment.NewLine &
                 "Settings → Developer settings → Personal access tokens → Fine-grained tokens → Generate new token." & Environment.NewLine &
                 "• Repository access: Only select repositories → τα repos των πρόσθετων" & Environment.NewLine &
                 "• Permissions → Repository permissions → Contents: Read-only" & Environment.NewLine &
                 "• Λήξη: όποια θέλετε (όταν λήξει, βάζετε νέο εδώ)", True, 460)
        AddLabel("Το κλειδί αποθηκεύεται κρυπτογραφημένο για τον λογαριασμό σας στα Windows και στέλνεται μόνο στο api.github.com.", True, 460)
        If hasToken Then txt.PlaceholderText = "υπάρχει αποθηκευμένο — γράψτε νέο για να το αλλάξετε"
        Content.Controls.Add(txt)
        chkClear.Visible = hasToken
        Content.Controls.Add(chkClear)
        AddButtons()
        AddHandler chkClear.CheckedChanged, Sub() txt.Enabled = Not chkClear.Checked
    End Sub

    Protected Overrides Function ValidateAndApply() As Boolean
        If chkClear.Checked Then
            Token = ""
            Return True
        End If
        Dim t = txt.Text.Trim()
        If t.Length = 0 Then
            Warn("Γράψτε το κλειδί.", txt)
            Return False
        End If
        If t.IndexOfAny({" "c, ControlChars.Cr, ControlChars.Lf}) >= 0 OrElse t.Length < 20 Then
            Warn("Αυτό δεν μοιάζει με κλειδί GitHub (π.χ. github_pat_…).", txt)
            Return False
        End If
        Token = t
        Return True
    End Function

End Class
