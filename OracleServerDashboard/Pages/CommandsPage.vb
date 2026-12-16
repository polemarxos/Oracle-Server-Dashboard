Option Strict On
Option Explicit On

Imports System.Threading
Imports OracleServerDashboard.Core

''' <summary>Run commands on the server and see their output live. For nano/htop use the Terminal button.</summary>
Public Class CommandsPage
    Inherits PageBase

    Private Const MaxOutputChars As Integer = 400_000

    Private ReadOnly quick As New FlowLayoutPanel() With {.Dock = DockStyle.Top, .AutoSize = True, .WrapContents = True, .BackColor = Theme.Surface, .Padding = New Padding(0, 0, 0, 8)}
    Private ReadOnly btnSaveQuick As Button = MakeButton("Αποθήκευση εντολής", ButtonKind.Ghost, IcoAdd)
    Private ReadOnly output As New RichTextBox()
    Private ReadOnly lblPrompt As New Label() With {.AutoSize = True, .Font = Theme.MonoFont, .ForeColor = Theme.Accent, .Margin = New Padding(0, 7, 6, 0), .BackColor = Theme.Surface}
    Private ReadOnly txtInput As New TextBox() With {.Font = Theme.MonoFont, .BorderStyle = BorderStyle.FixedSingle, .Margin = New Padding(0, 3, 8, 0)}
    Private ReadOnly btnRun As Button = MakeButton("Εκτέλεση", ButtonKind.Primary, IcoPlay)
    Private ReadOnly btnStop As Button = MakeButton("Διακοπή", ButtonKind.Secondary, IcoStop)
    Private ReadOnly btnClear As Button = MakeButton("Καθαρισμός", ButtonKind.Ghost)

    Private ReadOnly _history As New List(Of String)
    Private _historyIndex As Integer
    Private _cwd As String = ""
    Private _running As CancellationTokenSource
    Private ReadOnly _tip As New ToolTip()
    Private _atLineStart As Boolean = True

    Public Sub New(host As IHost)
        MyBase.New(host, "Εντολές", "Εκτέλεση εντολών στον server. Για nano, htop κ.λπ. χρησιμοποιήστε το «Τερματικό» επάνω δεξιά.")

        output.Dock = DockStyle.Fill
        output.ReadOnly = True
        output.BorderStyle = BorderStyle.None
        output.BackColor = Theme.ConsoleBack
        output.ForeColor = Theme.ConsoleText
        output.Font = Theme.MonoFont
        output.WordWrap = False
        output.DetectUrls = False
        output.ScrollBars = RichTextBoxScrollBars.Both
        Dim consoleFrame As New Panel() With {.Dock = DockStyle.Fill, .BackColor = Theme.ConsoleBack, .Padding = New Padding(10, 8, 4, 4)}
        consoleFrame.Controls.Add(output)

        Dim inputRow As New TableLayoutPanel() With {.Dock = DockStyle.Bottom, .AutoSize = True, .ColumnCount = 5, .BackColor = Theme.Surface, .Padding = New Padding(0, 10, 0, 0)}
        inputRow.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
        inputRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        inputRow.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
        inputRow.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
        inputRow.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
        txtInput.Dock = DockStyle.Fill
        btnClear.Margin = Padding.Empty
        inputRow.Controls.AddRange({lblPrompt, txtInput, btnRun, btnStop, btnClear})

        Dim card As New Card() With {.Dock = DockStyle.Fill}
        card.Controls.Add(consoleFrame)
        card.Controls.Add(inputRow)
        card.Controls.Add(quick)
        Body.Controls.Add(card)

        AddHandler btnRun.Click, Async Sub() Await RunInputAsync()
        AddHandler btnStop.Click, Sub() _running?.Cancel()
        AddHandler btnClear.Click, Sub()
                                       output.Clear()
                                       _atLineStart = True
                                   End Sub
        AddHandler btnSaveQuick.Click, Sub() SaveQuickCommand()
        AddHandler txtInput.KeyDown, AddressOf OnInputKey
        output.Text = "Δεν υπάρχει σύνδεση." & vbLf
        UpdateUi()
    End Sub

    Public ReadOnly Property IsBusy As Boolean
        Get
            Return _running IsNot Nothing
        End Get
    End Property

    Public Overrides Sub OnConnectionChanged()
        _running?.Cancel()
        _cwd = ""
        If Connected() Then
            WriteLine($"Συνδέθηκε στο {Host.Profile.User}@{Host.Profile.Host}.", Theme.Muted)
        Else
            WriteLine("Αποσυνδέθηκε.", Theme.Muted)
        End If
        LoadQuickCommands()
        UpdateUi()
    End Sub

    Public Overrides Sub OnShown()
        txtInput.Focus()
    End Sub

    Private Sub UpdateUi()
        Dim busy = _running IsNot Nothing
        Dim ok = Connected()
        txtInput.Enabled = ok AndAlso Not busy
        btnRun.Enabled = ok AndAlso Not busy
        btnStop.Enabled = busy
        btnSaveQuick.Enabled = ok
        For Each b In quick.Controls.OfType(Of Button)().Where(Function(x) x IsNot btnSaveQuick)
            b.Enabled = ok AndAlso Not busy
        Next
        lblPrompt.Text = If(ok, $"{Host.Profile.User}@{Commands.PromptPath(_cwd, Host.Profile.User)} $", "$")
    End Sub

    ' ---------------- quick commands ----------------

    Private Sub LoadQuickCommands()
        quick.SuspendLayout()
        For Each c In quick.Controls.Cast(Of Control)().ToList()
            If c IsNot btnSaveQuick Then c.Dispose()
        Next
        quick.Controls.Clear()
        If Host.Profile IsNot Nothing AndAlso Connected() Then
            For Each q In Host.Profile.QuickCommands
                Dim qc = q
                Dim b = MakeButton(q.Name, ButtonKind.Secondary)
                b.Margin = New Padding(0, 0, 6, 6)
                _tip.SetToolTip(b, q.Command & Environment.NewLine & "(δεξί κλικ για διαγραφή)")
                AddHandler b.Click, Async Sub() Await RunAsync(qc.Command)
                Dim menu As New ContextMenuStrip()
                menu.Items.Add("Διαγραφή", Nothing, Sub() RemoveQuickCommand(qc))
                b.ContextMenuStrip = menu
                quick.Controls.Add(b)
            Next
        End If
        btnSaveQuick.Margin = New Padding(0, 0, 0, 6)
        quick.Controls.Add(btnSaveQuick)
        quick.ResumeLayout()
        UpdateUi()
    End Sub

    Private Sub SaveQuickCommand()
        Dim cmd = txtInput.Text.Trim()
        If cmd.Length = 0 AndAlso _history.Count > 0 Then cmd = _history(_history.Count - 1)
        If cmd.Length = 0 Then
            ShowWarning("Γράψτε πρώτα την εντολή στο πεδίο κάτω και μετά πατήστε «Αποθήκευση εντολής».")
            Return
        End If
        Dim name = InputDialog.Ask(FindForm(), "Αποθήκευση εντολής", "Όνομα κουμπιού για την εντολή:" & Environment.NewLine & cmd,
                                   If(cmd.Length > 24, cmd.Substring(0, 24) & "…", cmd))
        If String.IsNullOrWhiteSpace(name) Then Return
        Host.Profile.QuickCommands.Add(New QuickCommand With {.Name = name.Trim(), .Command = cmd})
        Host.SaveProfiles()
        LoadQuickCommands()
    End Sub

    Private Sub RemoveQuickCommand(q As QuickCommand)
        If Not Confirm($"Διαγραφή του κουμπιού «{q.Name}»;") Then Return
        Host.Profile.QuickCommands.Remove(q)
        Host.SaveProfiles()
        LoadQuickCommands()
    End Sub

    ' ---------------- running ----------------

    Private Sub OnInputKey(sender As Object, e As KeyEventArgs)
        Select Case e.KeyCode
            Case Keys.Enter
                e.SuppressKeyPress = True
                Dim ignored = RunInputAsync()
            Case Keys.Up
                e.SuppressKeyPress = True
                If _history.Count > 0 Then
                    _historyIndex = Math.Max(0, _historyIndex - 1)
                    SetInput(_history(_historyIndex))
                End If
            Case Keys.Down
                e.SuppressKeyPress = True
                If _historyIndex < _history.Count - 1 Then
                    _historyIndex += 1
                    SetInput(_history(_historyIndex))
                Else
                    _historyIndex = _history.Count
                    SetInput("")
                End If
            Case Keys.C
                If e.Control AndAlso txtInput.SelectionLength = 0 Then _running?.Cancel()
        End Select
    End Sub

    Private Sub SetInput(t As String)
        txtInput.Text = t
        txtInput.SelectionStart = t.Length
    End Sub

    Private Async Function RunInputAsync() As Task
        Dim cmd = txtInput.Text.Trim()
        If cmd.Length = 0 Then Return
        If Await RunAsync(cmd) Then txtInput.Clear()
    End Function

    ''' <summary>Runs one command typed by the user (or from a saved button). Returns False if it did not start.</summary>
    Public Async Function RunAsync(cmd As String) As Task(Of Boolean)
        If Not Connected() OrElse _running IsNot Nothing Then Return False
        Dim reason = Commands.DangerReason(cmd)
        If reason IsNot Nothing AndAlso Not Confirm($"Η εντολή{Environment.NewLine}{Environment.NewLine}{cmd}{Environment.NewLine}{Environment.NewLine}{Char.ToUpper(reason(0))}{reason.Substring(1)}. Να εκτελεστεί;", True) Then Return False

        If _history.Count = 0 OrElse _history(_history.Count - 1) <> cmd Then _history.Add(cmd)
        If _history.Count > 200 Then _history.RemoveAt(0)
        _historyIndex = _history.Count

        WriteLine(lblPrompt.Text & " " & cmd, Theme.Accent)

        Dim cdCmd = Commands.BuildCd(_cwd, cmd)
        If cdCmd IsNot Nothing Then
            Await RunCdAsync(cdCmd)
            Return True
        End If
        Await ExecuteAsync(Commands.BuildRun(_cwd, cmd))
        Return True
    End Function

    ''' <summary>Runs a prepared script (e.g. the desktop install) with a heading. Returns the exit code, -1 if not run.</summary>
    Public Async Function RunScriptAsync(title As String, script As String) As Task(Of Integer)
        If Not Connected() OrElse _running IsNot Nothing Then Return -1
        WriteLine("── " & title & " ──", Theme.Accent)
        Return Await ExecuteAsync("export TERM=dumb DEBIAN_FRONTEND=noninteractive; (" & vbLf & script & vbLf & ") 2>&1 </dev/null")
    End Function

    Private Async Function RunCdAsync(cdCmd As String) As Task
        Dim session = Host.Session
        Try
            Dim res = Await session.RunAsync(cdCmd, TimeSpan.FromSeconds(15), Host.Token)
            Dim text = (res.Output & res.Error).Trim()
            If res.ExitCode = 0 AndAlso text.StartsWith("/", StringComparison.Ordinal) AndAlso Not text.Contains(vbLf) Then
                _cwd = text
            Else
                WriteLine(Commands.StripAnsi(text), Theme.ConsoleText)
            End If
        Catch ex As Exception When Not TypeOf ex Is OperationCanceledException
            WriteLine(Host.Friendly(ex), Color.FromArgb(255, 123, 114))
        End Try
        UpdateUi()
    End Function

    Private Async Function ExecuteAsync(command As String) As Task(Of Integer)
        Dim session = Host.Session
        Dim cts = CancellationTokenSource.CreateLinkedTokenSource(Host.Token)
        _running = cts
        UpdateUi()
        Dim code = -1
        Try
            code = Await session.RunStreamingAsync(command, Sub(chunk) AppendFromWorker(chunk), cts.Token)
            If code <> 0 Then WriteLine($"[κωδικός εξόδου {code}]", Color.FromArgb(255, 123, 114))
        Catch ex As OperationCanceledException
            WriteLine("[διακόπηκε]", Color.FromArgb(255, 196, 0))
        Catch ex As Exception
            WriteLine(Host.Friendly(ex), Color.FromArgb(255, 123, 114))
        Finally
            cts.Dispose()
            _running = Nothing
            If Not IsDisposed Then
                UpdateUi()
                If txtInput.Enabled AndAlso Visible Then txtInput.Focus()
            End If
        End Try
        Return code
    End Function

    ' ---------------- output ----------------

    Private Sub AppendFromWorker(chunk As String)
        If IsDisposed OrElse Not IsHandleCreated Then Return
        BeginInvoke(Sub() Append(Commands.StripAnsi(chunk).Replace(vbCr & vbLf, vbLf).Replace(vbCr, ""), Theme.ConsoleText))
    End Sub

    Private Sub WriteLine(text As String, color As Color)
        If Not _atLineStart Then Append(vbLf, color)
        Append(text & vbLf, color)
    End Sub

    Private Sub Append(text As String, color As Color)
        If output.TextLength > MaxOutputChars Then
            output.Select(0, output.TextLength - MaxOutputChars \ 2)
            output.ReadOnly = False
            output.SelectedText = ""
            output.ReadOnly = True
        End If
        output.SelectionStart = output.TextLength
        output.SelectionLength = 0
        output.SelectionColor = color
        output.AppendText(text)
        If text.Length > 0 Then _atLineStart = text.EndsWith(vbLf, StringComparison.Ordinal)
        output.ScrollToCaret()
    End Sub

End Class
