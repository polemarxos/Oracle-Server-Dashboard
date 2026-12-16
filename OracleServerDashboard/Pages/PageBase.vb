Option Strict On
Option Explicit On

Imports System.Threading
Imports OracleServerDashboard.Core

''' <summary>What the pages need from the main window.</summary>
Public Interface IHost
    ReadOnly Property Session As SshSession
    ReadOnly Property Profile As ServerProfile
    ReadOnly Property Token As CancellationToken
    Sub SaveProfiles()
    Function Friendly(ex As Exception) As String
    ''' <summary>Shows the Commands page and runs a script there with live output. Returns the exit code (-1 if it did not run).</summary>
    Function RunOnCommandsPageAsync(title As String, script As String) As Task(Of Integer)
End Interface

''' <summary>A page: title, optional subtitle, and content below. Light grey background, white cards.</summary>
Public Class PageBase
    Inherits UserControl

    Protected ReadOnly Host As IHost
    Protected ReadOnly Body As New Panel() With {.Dock = DockStyle.Fill, .BackColor = Theme.Back}
    Private ReadOnly _subtitle As New Label() With {.AutoSize = True, .ForeColor = Theme.Muted, .Font = Theme.UiFont, .Margin = New Padding(0, 0, 0, 12)}

    Public Sub New(host As IHost, title As String, subtitle As String)
        Me.Host = host
        BackColor = Theme.Back
        Font = Theme.UiFont
        Dock = DockStyle.Fill
        Padding = New Padding(24, 18, 24, 16)
        Visible = False

        Dim head As New FlowLayoutPanel() With {.Dock = DockStyle.Top, .AutoSize = True, .FlowDirection = FlowDirection.TopDown, .WrapContents = False, .BackColor = Theme.Back}
        head.Controls.Add(New Label() With {.Text = title, .AutoSize = True, .Font = Theme.PageTitleFont, .ForeColor = Theme.Text, .Margin = New Padding(0, 0, 0, 2)})
        _subtitle.Text = subtitle
        head.Controls.Add(_subtitle)
        Controls.Add(Body)
        Controls.Add(head)
    End Sub

    Public Property Subtitle As String
        Get
            Return _subtitle.Text
        End Get
        Set(value As String)
            _subtitle.Text = value
        End Set
    End Property

    ''' <summary>Called when a server connects (fresh state) or disconnects (Host.Session is Nothing).</summary>
    Public Overridable Sub OnConnectionChanged()
    End Sub

    ''' <summary>Called when the page becomes visible.</summary>
    Public Overridable Sub OnShown()
    End Sub

    Protected Function Connected() As Boolean
        Return Host.Session IsNot Nothing
    End Function

    Protected Sub ShowWarning(message As String)
        MessageBox.Show(FindForm(), message, "Oracle Server Dashboard", MessageBoxButtons.OK, MessageBoxIcon.Warning)
    End Sub

    Protected Function Confirm(message As String, Optional warning As Boolean = False) As Boolean
        Return MessageBox.Show(FindForm(), message, "Oracle Server Dashboard", MessageBoxButtons.YesNo,
                               If(warning, MessageBoxIcon.Warning, MessageBoxIcon.Question), MessageBoxDefaultButton.Button2) = DialogResult.Yes
    End Function

    ''' <summary>
    ''' A toolbar with a left group and a right group. Returns the bar (dock it) and the two
    ''' flow panels to add buttons to.
    ''' </summary>
    Protected Shared Function Toolbar(ByRef left As FlowLayoutPanel, ByRef right As FlowLayoutPanel) As TableLayoutPanel
        Dim bar As New TableLayoutPanel() With {.Dock = DockStyle.Top, .AutoSize = True, .ColumnCount = 2, .RowCount = 1,
                                                .BackColor = Theme.Surface, .Margin = Padding.Empty, .Padding = New Padding(0, 0, 0, 10)}
        bar.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        bar.ColumnStyles.Add(New ColumnStyle(SizeType.AutoSize))
        left = New FlowLayoutPanel() With {.AutoSize = True, .WrapContents = False, .Dock = DockStyle.Fill, .Margin = Padding.Empty, .BackColor = Theme.Surface}
        right = New FlowLayoutPanel() With {.AutoSize = True, .WrapContents = False, .Anchor = AnchorStyles.Right, .Margin = Padding.Empty, .BackColor = Theme.Surface}
        bar.Controls.Add(left, 0, 0)
        bar.Controls.Add(right, 1, 0)
        Return bar
    End Function

    Protected Shared Function SearchBox(placeholder As String, width As Integer) As TextBox
        Return New TextBox() With {.PlaceholderText = placeholder, .Width = width, .BorderStyle = BorderStyle.FixedSingle,
                                   .Margin = New Padding(0, 2, 10, 0), .Font = Theme.UiFont}
    End Function

End Class
