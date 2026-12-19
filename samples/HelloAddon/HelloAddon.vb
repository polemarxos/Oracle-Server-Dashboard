Option Strict On
Option Explicit On

''' <summary>
''' The smallest useful add-on: one page that shows how to run commands, keep settings,
''' send a notification and call an HTTP service that listens only on the server.
''' </summary>
Public Class HelloAddon
    Implements IAddon

    Private _host As IAddonHost
    Private _page As HelloPage

    Public Sub Initialize(host As IAddonHost) Implements IAddon.Initialize
        _host = host
    End Sub

    Public Function CreatePages() As IEnumerable(Of AddonPage) Implements IAddon.CreatePages
        _page = New HelloPage(_host)
        Dim page As New AddonPage("Hello", _page, Theme.IcoPuzzle, "Παράδειγμα πρόσθετου.")
        page.Shown = AddressOf _page.Refresh
        Return {page}
    End Function

    Public Sub Shutdown() Implements IAddon.Shutdown
        ' nothing running in the background
    End Sub

End Class

Friend Class HelloPage
    Inherits UserControl

    Private ReadOnly _host As IAddonHost
    Private ReadOnly lblServer As New Label() With {.AutoSize = True, .Font = Theme.UiFontBold, .ForeColor = Theme.Text}
    Private ReadOnly output As New TextBox() With {.Multiline = True, .ReadOnly = True, .ScrollBars = ScrollBars.Vertical, .Dock = DockStyle.Fill,
                                                   .Font = Theme.MonoFont, .BackColor = Theme.ConsoleBack, .ForeColor = Theme.ConsoleText, .BorderStyle = BorderStyle.None}
    Private ReadOnly txtNote As New TextBox() With {.Width = 260, .BorderStyle = BorderStyle.FixedSingle}
    Private ReadOnly numPort As New NumericUpDown() With {.Minimum = 1, .Maximum = 65535, .Value = 8080, .Width = 80}
    Private ReadOnly buttons As New List(Of Button)

    Public Sub New(host As IAddonHost)
        _host = host
        BackColor = Theme.Back
        Font = Theme.UiFont

        Dim card As New Card() With {.Dock = DockStyle.Fill}
        Dim bar As New FlowLayoutPanel() With {.Dock = DockStyle.Top, .AutoSize = True, .BackColor = Theme.Surface, .Padding = New Padding(0, 0, 0, 10)}
        Dim btnUptime = Theme.MakeButton("Uptime", ButtonKind.Primary, Theme.IcoPlay)
        Dim btnNotify = Theme.MakeButton("Ειδοποίηση", ButtonKind.Secondary, Theme.IcoBell)
        Dim btnHttp = Theme.MakeButton("HTTP στη θύρα", ButtonKind.Secondary)
        Dim btnSave = Theme.MakeButton("Αποθήκευση σημείωσης", ButtonKind.Ghost)
        buttons.AddRange({btnUptime, btnNotify, btnHttp})
        txtNote.Text = _host.GetSetting("note", "")
        bar.Controls.AddRange({btnUptime, btnNotify, btnHttp, numPort, txtNote, btnSave})

        card.Controls.Add(output)
        card.Controls.Add(bar)
        card.Controls.Add(lblServer)
        lblServer.Dock = DockStyle.Top
        Controls.Add(card)

        AddHandler btnUptime.Click, Async Sub() Await RunUptimeAsync()
        AddHandler btnNotify.Click, Sub() _host.Notify("Hello", "Μια δοκιμαστική ειδοποίηση από το πρόσθετο.")
        AddHandler btnHttp.Click, Async Sub() Await CallHttpAsync()
        AddHandler btnSave.Click, Sub()
                                      _host.SetSetting("note", txtNote.Text)
                                      _host.SaveSettings()
                                      Write("Η σημείωση αποθηκεύτηκε.")
                                  End Sub
        AddHandler _host.ConnectionChanged, Sub(s, e) Refresh()
        Refresh()
    End Sub

    Public Overloads Sub Refresh()
        Dim srv = _host.Server
        lblServer.Text = If(srv Is Nothing, "Δεν υπάρχει σύνδεση.", $"{srv.Name} · {srv.User}@{srv.Host}")
        For Each b In buttons
            b.Enabled = _host.IsConnected
        Next
    End Sub

    Private Sub Write(line As String)
        output.AppendText(line.Replace(vbLf, vbCrLf).TrimEnd() & vbCrLf)
    End Sub

    Private Async Function RunUptimeAsync() As Task
        Try
            Dim r = Await _host.RunAsync("uptime -p; df -h / | tail -1")
            Write(If(r.Success, r.Output, "Σφάλμα: " & r.Error))
        Catch ex As Exception
            Write("Σφάλμα: " & ex.Message)
        End Try
    End Function

    ''' <summary>How an admin add-on reaches an API that listens only on the server (e.g. 127.0.0.1:8080).</summary>
    Private Async Function CallHttpAsync() As Task
        Dim port = CInt(numPort.Value)
        Try
            Using http = Await _host.CreateHttpClientAsync(port)
                http.Timeout = TimeSpan.FromSeconds(10)
                Using resp = Await http.GetAsync("/")
                    Dim body = Await resp.Content.ReadAsStringAsync()
                    Write($"GET http://127.0.0.1:{port}/ στον server → {CInt(resp.StatusCode)} {resp.ReasonPhrase}")
                    Write(If(body.Length > 400, body.Substring(0, 400) & "…", body))
                End Using
            End Using
        Catch ex As Exception
            Write($"Θύρα {port}: {ex.Message}")
        End Try
    End Function

End Class
