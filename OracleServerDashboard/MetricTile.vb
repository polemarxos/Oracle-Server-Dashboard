Option Strict On
Option Explicit On

Imports System.Drawing.Drawing2D

''' <summary>A card with a title, a big value, a small line of detail and a history graph.</summary>
Public Class MetricTile
    Inherits Control

    Public Const MaxPoints As Integer = 120

    Private ReadOnly _history As New List(Of Double)
    Private _value As String = "—"
    Private _detail As String = ""
    Private _level As Integer   ' 0 normal, 1 warning, 2 alert

    ''' <summary>Fixed top of the graph (100 for percentages). 0 = scale to the highest value shown.</summary>
    <System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)>
    Public Property GraphMax As Double = 100

    Public Sub New(title As String)
        Text = title
        DoubleBuffered = True
        SetStyle(ControlStyles.ResizeRedraw Or ControlStyles.OptimizedDoubleBuffer Or ControlStyles.AllPaintingInWmPaint Or ControlStyles.UserPaint, True)
        Size = New Size(260, 140)
        Margin = New Padding(6)
        Font = New Font("Segoe UI", 9.0F)
    End Sub

    Public Sub SetValue(value As String, detail As String, level As Integer)
        _value = value : _detail = detail : _level = level
        Invalidate()
    End Sub

    Public Sub AddPoint(v As Double)
        _history.Add(v)
        If _history.Count > MaxPoints Then _history.RemoveAt(0)
        Invalidate()
    End Sub

    Public Sub Clear()
        _history.Clear()
        _value = "—" : _detail = "" : _level = 0
        Invalidate()
    End Sub

    Private Function Accent() As Color
        Select Case _level
            Case 2 : Return Color.FromArgb(220, 60, 60)
            Case 1 : Return Color.FromArgb(230, 150, 30)
            Case Else : Return Color.FromArgb(40, 150, 220)
        End Select
    End Function

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        g.SmoothingMode = SmoothingMode.AntiAlias
        Dim k = DeviceDpi / 96.0F
        Dim dark = Application.IsDarkModeEnabled
        Dim back = If(dark, Color.FromArgb(38, 40, 46), Color.White)
        Dim border = If(dark, Color.FromArgb(70, 72, 80), Color.FromArgb(218, 222, 228))
        Dim fore = If(dark, Color.FromArgb(235, 235, 240), Color.FromArgb(30, 32, 36))
        Dim dim_ = If(dark, Color.FromArgb(160, 164, 175), Color.FromArgb(105, 110, 120))
        g.Clear(If(Parent IsNot Nothing, Parent.BackColor, back))

        Dim r As New Rectangle(0, 0, Width - 1, Height - 1)
        Using path = Rounded(r, 8), b As New SolidBrush(back), p As New Pen(border)
            g.FillPath(b, path)
            g.DrawPath(p, path)
        End Using

        Dim acc = Accent()
        Using strip As New SolidBrush(acc)
            g.FillRectangle(strip, 0, CInt(10 * k), CInt(4 * k), Height - CInt(20 * k))
        End Using

        Dim pad = CInt(14 * k)
        Using fTitle As New Font(Font.FontFamily, 9.0F), fVal As New Font(Font.FontFamily, 20.0F, FontStyle.Bold),
              fDet As New Font(Font.FontFamily, 8.5F)
            TextRenderer.DrawText(g, Text, fTitle, New Point(pad, CInt(8 * k)), dim_)
            TextRenderer.DrawText(g, _value, fVal, New Point(pad - 2, CInt(26 * k)), If(_level = 0, fore, acc))
            TextRenderer.DrawText(g, _detail, fDet, New Rectangle(pad, CInt(64 * k), Width - pad * 2, CInt(18 * k)), dim_,
                                  TextFormatFlags.EndEllipsis Or TextFormatFlags.Left)
        End Using

        ' History graph along the bottom
        Dim gr As New Rectangle(pad, CInt(86 * k), Width - pad * 2, Height - CInt(96 * k))
        If gr.Height < 10 OrElse _history.Count < 2 Then Return
        Dim top = If(GraphMax > 0, GraphMax, Math.Max(1, _history.Max()) * 1.15)
        Dim stepX = gr.Width / CSng(MaxPoints - 1)
        Dim startX = gr.Right - stepX * (_history.Count - 1)
        Dim pts(_history.Count - 1) As PointF
        For i = 0 To _history.Count - 1
            Dim v = Math.Max(0, Math.Min(top, _history(i)))
            pts(i) = New PointF(startX + i * stepX, gr.Bottom - CSng(v / top * gr.Height))
        Next
        Using area As New GraphicsPath()
            area.AddLine(pts(0).X, gr.Bottom, pts(0).X, pts(0).Y)
            area.AddLines(pts)
            area.AddLine(pts(pts.Length - 1).X, pts(pts.Length - 1).Y, pts(pts.Length - 1).X, gr.Bottom)
            area.CloseFigure()
            Using fill As New SolidBrush(Color.FromArgb(45, acc))
                g.FillPath(fill, area)
            End Using
        End Using
        Using line As New Pen(acc, 1.6F)
            g.DrawLines(line, pts)
        End Using
    End Sub

    Private Shared Function Rounded(r As Rectangle, radius As Integer) As GraphicsPath
        Dim p As New GraphicsPath()
        Dim d = radius * 2
        p.AddArc(r.X, r.Y, d, d, 180, 90)
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90)
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90)
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90)
        p.CloseFigure()
        Return p
    End Function

End Class
