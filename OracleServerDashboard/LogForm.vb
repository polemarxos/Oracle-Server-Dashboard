Option Strict On
Option Explicit On

''' <summary>Shows text from the server (service logs, command output).</summary>
Public Class LogForm
    Inherits Form

    Public Sub New(title As String, content As String)
        Text = title
        Icon = Program.AppIcon()
        StartPosition = FormStartPosition.CenterParent
        AutoScaleDimensions = New SizeF(96.0F, 96.0F)
        AutoScaleMode = AutoScaleMode.Dpi
        Size = New Size(900, 560)
        Dim box As New TextBox() With {
            .Multiline = True, .ReadOnly = True, .ScrollBars = ScrollBars.Both, .WordWrap = False,
            .Dock = DockStyle.Fill, .Font = New Font("Cascadia Mono", 9.0F),
            .Text = If(String.IsNullOrWhiteSpace(content), "(χωρίς εγγραφές)", content.Replace(vbCrLf, vbLf).Replace(vbLf, vbCrLf))}
        If box.Font.Name <> "Cascadia Mono" Then box.Font = New Font("Consolas", 9.0F)
        Controls.Add(box)
        AddHandler Shown, Sub()
                              box.SelectionStart = box.TextLength
                              box.ScrollToCaret()
                          End Sub
    End Sub

End Class
