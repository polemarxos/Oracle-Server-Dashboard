Option Strict On
Option Explicit On

Imports System.Drawing.Drawing2D
Imports System.Drawing.Text

''' <summary>One light, calm look for the whole app: neutral greys, one blue accent, white cards.</summary>
Public Module Theme

    Public ReadOnly Back As Color = Color.FromArgb(244, 245, 247)
    Public ReadOnly Surface As Color = Color.White
    Public ReadOnly Border As Color = Color.FromArgb(222, 225, 230)
    Public ReadOnly Text As Color = Color.FromArgb(31, 35, 40)
    Public ReadOnly Muted As Color = Color.FromArgb(101, 109, 118)
    Public ReadOnly Accent As Color = Color.FromArgb(37, 99, 235)
    Public ReadOnly AccentHover As Color = Color.FromArgb(29, 78, 216)
    Public ReadOnly AccentSoft As Color = Color.FromArgb(232, 240, 254)
    Public ReadOnly Hover As Color = Color.FromArgb(238, 240, 243)
    Public ReadOnly Danger As Color = Color.FromArgb(209, 36, 47)
    Public ReadOnly Success As Color = Color.FromArgb(26, 127, 55)
    Public ReadOnly Warning As Color = Color.FromArgb(191, 135, 0)
    Public ReadOnly ConsoleBack As Color = Color.FromArgb(24, 26, 31)
    Public ReadOnly ConsoleText As Color = Color.FromArgb(220, 223, 228)

    Public ReadOnly UiFont As New Font("Segoe UI", 9.0F)
    Public ReadOnly UiFontBold As New Font("Segoe UI Semibold", 9.0F)
    Public ReadOnly TitleFont As New Font("Segoe UI Semibold", 13.0F)
    Public ReadOnly PageTitleFont As New Font("Segoe UI Semibold", 15.0F)
    Public ReadOnly MonoFont As Font = PickFont({"Cascadia Mono", "Consolas"}, 9.5F)
    Public ReadOnly IconFont As Font = PickFont({"Segoe Fluent Icons", "Segoe MDL2 Assets"}, 11.0F)

    ' Segoe MDL2 / Fluent icon code points (same in both fonts)
    Public Const IcoHome As String = ChrW(&HE80F)
    Public Const IcoServices As String = ChrW(&HE912)
    Public Const IcoCommand As String = ChrW(&HE756)
    Public Const IcoFolder As String = ChrW(&HE8B7)
    Public Const IcoBell As String = ChrW(&HEA8F)
    Public Const IcoDesktop As String = ChrW(&HE7F4)
    Public Const IcoMore As String = ChrW(&HE712)
    Public Const IcoRefresh As String = ChrW(&HE72C)
    Public Const IcoUp As String = ChrW(&HE74A)
    Public Const IcoBack As String = ChrW(&HE72B)
    Public Const IcoUpload As String = ChrW(&HE898)
    Public Const IcoDownload As String = ChrW(&HE896)
    Public Const IcoNewFolder As String = ChrW(&HE8F4)
    Public Const IcoRename As String = ChrW(&HE8AC)
    Public Const IcoDelete As String = ChrW(&HE74D)
    Public Const IcoPlay As String = ChrW(&HE768)
    Public Const IcoStop As String = ChrW(&HE71A)
    Public Const IcoAdd As String = ChrW(&HE710)
    Public Const IcoFile As String = ChrW(&HE7C3)
    Public Const IcoChip As String = ChrW(&HE950)
    Public Const IcoPuzzle As String = ChrW(&HEA86)

    Private Function PickFont(names As String(), size As Single) As Font
        Using installed As New InstalledFontCollection()
            For Each n In names
                If installed.Families.Any(Function(f) f.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) Then Return New Font(n, size)
            Next
        End Using
        Return New Font(FontFamily.GenericMonospace, size)
    End Function

    Public Enum ButtonKind
        Primary
        Secondary
        Ghost
        Danger
    End Enum

    Public Function MakeButton(caption As String, kind As ButtonKind, Optional icon As String = Nothing) As Button
        Dim b As New Button() With {
            .Text = If(icon Is Nothing, caption, caption),
            .AutoSize = True,
            .AutoSizeMode = AutoSizeMode.GrowAndShrink,
            .FlatStyle = FlatStyle.Flat,
            .Font = If(kind = ButtonKind.Primary, UiFontBold, UiFont),
            .Padding = New Padding(10, 3, 10, 3),
            .Margin = New Padding(0, 0, 6, 0),
            .Cursor = Cursors.Hand,
            .UseVisualStyleBackColor = False,
            .TextImageRelation = TextImageRelation.ImageBeforeText}
        If icon IsNot Nothing Then
            b.Image = GlyphImage(icon, If(kind = ButtonKind.Primary, Color.White, If(kind = ButtonKind.Danger, Danger, Text)))
            b.ImageAlign = ContentAlignment.MiddleLeft
        End If
        ApplyKind(b, kind)
        Return b
    End Function

    ''' <summary>Square button with only an icon; the label goes in the tooltip and for screen readers.</summary>
    Public Function IconButton(glyph As String, tip As String, Optional kind As ButtonKind = ButtonKind.Ghost) As Button
        Dim b = MakeButton("", kind, glyph)
        b.Padding = New Padding(5, 3, 5, 3)
        b.Margin = New Padding(0, 0, 4, 0)
        b.AccessibleName = tip
        Dim t As New ToolTip()
        t.SetToolTip(b, tip)
        Return b
    End Function

    Public Sub ApplyKind(b As Button, kind As ButtonKind)
        b.FlatAppearance.BorderSize = 1
        Select Case kind
            Case ButtonKind.Primary
                b.BackColor = Accent : b.ForeColor = Color.White
                b.FlatAppearance.BorderColor = Accent
                b.FlatAppearance.MouseOverBackColor = AccentHover
                b.FlatAppearance.MouseDownBackColor = AccentHover
            Case ButtonKind.Secondary
                b.BackColor = Surface : b.ForeColor = Text
                b.FlatAppearance.BorderColor = Border
                b.FlatAppearance.MouseOverBackColor = Hover
                b.FlatAppearance.MouseDownBackColor = Border
            Case ButtonKind.Ghost
                b.BackColor = Surface : b.ForeColor = Text
                b.FlatAppearance.BorderSize = 0
                b.FlatAppearance.MouseOverBackColor = Hover
                b.FlatAppearance.MouseDownBackColor = Border
            Case ButtonKind.Danger
                b.BackColor = Surface : b.ForeColor = Danger
                b.FlatAppearance.BorderColor = Border
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(255, 235, 236)
                b.FlatAppearance.MouseDownBackColor = Color.FromArgb(255, 220, 222)
        End Select
    End Sub

    ''' <summary>Renders an icon-font glyph to a small bitmap (for buttons and list icons).</summary>
    Public Function GlyphImage(glyph As String, color As Color, Optional sizePx As Integer = 16) As Bitmap
        Dim bmp As New Bitmap(sizePx, sizePx)
        Using g = Graphics.FromImage(bmp), f As New Font(IconFont.FontFamily, sizePx * 0.72F, GraphicsUnit.Pixel), br As New SolidBrush(color)
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit
            Dim sz = g.MeasureString(glyph, f, PointF.Empty, StringFormat.GenericTypographic)
            g.DrawString(glyph, f, br, (sizePx - sz.Width) / 2, (sizePx - sz.Height) / 2, StringFormat.GenericTypographic)
        End Using
        Return bmp
    End Function

    Public Function RoundedRect(r As Rectangle, radius As Integer) As GraphicsPath
        Dim p As New GraphicsPath()
        Dim d = Math.Max(1, radius * 2)
        p.AddArc(r.X, r.Y, d, d, 180, 90)
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90)
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90)
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90)
        p.CloseFigure()
        Return p
    End Function

    Public Sub StyleList(lv As ListView)
        lv.BorderStyle = BorderStyle.None
        lv.BackColor = Surface
        lv.ForeColor = Text
        lv.Font = UiFont
        lv.FullRowSelect = True
        lv.View = View.Details
        lv.HideSelection = False
    End Sub

End Module

''' <summary>White rounded panel with a thin border; the building block of every page.</summary>
Public Class Card
    Inherits Panel

    Public Sub New()
        DoubleBuffered = True
        BackColor = Theme.Surface
        Padding = New Padding(14)
        Margin = New Padding(0, 0, 0, 12)
        SetStyle(ControlStyles.ResizeRedraw, True)
    End Sub

    Protected Overrides Sub OnPaintBackground(e As PaintEventArgs)
        Dim g = e.Graphics
        g.Clear(If(Parent IsNot Nothing, Parent.BackColor, Theme.Back))
        g.SmoothingMode = SmoothingMode.AntiAlias
        Using path = Theme.RoundedRect(New Rectangle(0, 0, Width - 1, Height - 1), 8), b As New SolidBrush(Theme.Surface), p As New Pen(Theme.Border)
            g.FillPath(b, path)
            g.DrawPath(p, path)
        End Using
    End Sub

End Class

''' <summary>Entry in the left navigation: icon + label, blue bar and tint when selected.</summary>
Public Class NavButton
    Inherits Control

    Private _selected As Boolean
    Private _hover As Boolean
    Public Property Glyph As String = ""
    Public Property Badge As Integer

    Public Sub New(caption As String, glyphText As String)
        Text = caption
        Glyph = glyphText
        DoubleBuffered = True
        Cursor = Cursors.Hand
        Height = 38
        Dock = DockStyle.Top
        Font = Theme.UiFont
        SetStyle(ControlStyles.Selectable, True)
    End Sub

    Public Property Selected As Boolean
        Get
            Return _selected
        End Get
        Set(value As Boolean)
            _selected = value
            Invalidate()
        End Set
    End Property

    Protected Overrides Sub OnMouseEnter(e As EventArgs)
        _hover = True : Invalidate() : MyBase.OnMouseEnter(e)
    End Sub

    Protected Overrides Sub OnMouseLeave(e As EventArgs)
        _hover = False : Invalidate() : MyBase.OnMouseLeave(e)
    End Sub

    Protected Overrides Sub OnKeyDown(e As KeyEventArgs)
        If e.KeyCode = Keys.Enter OrElse e.KeyCode = Keys.Space Then OnClick(EventArgs.Empty)
        MyBase.OnKeyDown(e)
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        g.SmoothingMode = SmoothingMode.AntiAlias
        g.Clear(Theme.Surface)
        Dim k = DeviceDpi / 96.0F
        Dim r As New Rectangle(CInt(8 * k), CInt(2 * k), Width - CInt(16 * k), Height - CInt(4 * k))
        If _selected OrElse _hover Then
            Using path = Theme.RoundedRect(r, CInt(6 * k)), b As New SolidBrush(If(_selected, Theme.AccentSoft, Theme.Hover))
                g.FillPath(b, path)
            End Using
        End If
        If _selected Then
            Using b As New SolidBrush(Theme.Accent)
                g.FillRectangle(b, r.X, r.Y + CInt(8 * k), CInt(3 * k), r.Height - CInt(16 * k))
            End Using
        End If
        Dim fore = If(_selected, Theme.Accent, Theme.Text)
        TextRenderer.DrawText(g, Glyph, Theme.IconFont, New Rectangle(r.X + CInt(12 * k), r.Y, CInt(24 * k), r.Height), fore,
                              TextFormatFlags.VerticalCenter Or TextFormatFlags.HorizontalCenter)
        TextRenderer.DrawText(g, Text, If(_selected, Theme.UiFontBold, Theme.UiFont), New Rectangle(r.X + CInt(44 * k), r.Y, r.Width - CInt(80 * k), r.Height), fore,
                              TextFormatFlags.VerticalCenter Or TextFormatFlags.Left Or TextFormatFlags.EndEllipsis)
        If Badge > 0 Then
            Dim t = If(Badge > 99, "99+", Badge.ToString())
            Dim bw = CInt(26 * k), bh = CInt(18 * k)
            Dim br As New Rectangle(r.Right - bw - CInt(8 * k), r.Y + (r.Height - bh) \ 2, bw, bh)
            Using path = Theme.RoundedRect(br, bh \ 2), b As New SolidBrush(Theme.Danger)
                g.FillPath(b, path)
            End Using
            TextRenderer.DrawText(g, t, Theme.UiFontBold, br, Color.White, TextFormatFlags.VerticalCenter Or TextFormatFlags.HorizontalCenter)
        End If
        If Focused AndAlso ShowFocusCues Then ControlPaint.DrawFocusRectangle(g, r)
    End Sub

End Class

''' <summary>Small round status light (green connected, amber connecting, red offline, grey idle).</summary>
Public Class StatusDot
    Inherits Control

    Private _color As Color = Theme.Muted

    Public Sub New()
        DoubleBuffered = True
        Size = New Size(10, 10)
        Margin = New Padding(0, 0, 6, 0)
    End Sub

    Public Property DotColor As Color
        Get
            Return _color
        End Get
        Set(value As Color)
            _color = value : Invalidate()
        End Set
    End Property

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias
        e.Graphics.Clear(If(Parent IsNot Nothing, Parent.BackColor, Theme.Surface))
        Using b As New SolidBrush(_color)
            e.Graphics.FillEllipse(b, 0, 0, Width - 1, Height - 1)
        End Using
    End Sub

End Class
