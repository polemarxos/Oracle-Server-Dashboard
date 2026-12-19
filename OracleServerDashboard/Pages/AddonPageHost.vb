Option Strict On
Option Explicit On

''' <summary>Shows an add-on's page inside the app's frame (title, subtitle, grey background).</summary>
Public Class AddonPageHost
    Inherits PageBase

    Public ReadOnly Property AddonPage As AddonPage

    Public Sub New(host As IHost, page As AddonPage)
        MyBase.New(host, page.Title, page.Subtitle)
        AddonPage = page
        page.Content.Dock = DockStyle.Fill
        Body.Controls.Add(page.Content)
    End Sub

    Public Overrides Sub OnShown()
        Try
            AddonPage.Shown?.Invoke()
        Catch ex As Exception
            ShowWarning("Σφάλμα στο πρόσθετο: " & ex.Message)
        End Try
    End Sub

End Class
