Option Strict On
Option Explicit On

Imports System.Globalization

Namespace Core

    Public Module Fmt

        Private ReadOnly Units As String() = {"B", "KB", "MB", "GB", "TB", "PB"}

        Public Function Bytes(value As Double) As String
            If value < 0 Then value = 0
            Dim i = 0
            While value >= 1024 AndAlso i < Units.Length - 1
                value /= 1024 : i += 1
            End While
            Dim fmtStr = If(i = 0, "0", If(value < 10, "0.0", "0"))
            Return value.ToString(fmtStr, CultureInfo.CurrentCulture) & " " & Units(i)
        End Function

        Public Function Speed(bytesPerSec As Double) As String
            ' Network speed in bits, like ISPs show it (300 Mbps line).
            Dim bits = Math.Max(0, bytesPerSec) * 8
            If bits >= 1000000000 Then Return (bits / 1000000000).ToString("0.0", CultureInfo.CurrentCulture) & " Gbps"
            If bits >= 1000000 Then Return (bits / 1000000).ToString("0.0", CultureInfo.CurrentCulture) & " Mbps"
            If bits >= 1000 Then Return (bits / 1000).ToString("0", CultureInfo.CurrentCulture) & " Kbps"
            Return bits.ToString("0", CultureInfo.CurrentCulture) & " bps"
        End Function

        Public Function Uptime(seconds As Double) As String
            Dim t = TimeSpan.FromSeconds(Math.Max(0, seconds))
            If t.TotalDays >= 1 Then Return $"{Math.Floor(t.TotalDays):0} ημ. {t.Hours} ώρ."
            If t.TotalHours >= 1 Then Return $"{t.Hours} ώρ. {t.Minutes} λεπ."
            Return $"{t.Minutes} λεπ."
        End Function

        Public Function Percent(v As Double) As String
            Return v.ToString("0", CultureInfo.CurrentCulture) & "%"
        End Function

    End Module

End Namespace
