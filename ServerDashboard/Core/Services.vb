Option Strict On
Option Explicit On

Imports System.Text.RegularExpressions

Namespace Core

    Public Enum ServiceAction
        Start
        [Stop]
        Restart
    End Enum

    ''' <summary>systemd services: listing, safe commands, logs.</summary>
    Public Module Services

        Public Const ListCommand As String =
            "LC_ALL=C systemctl list-units --type=service --all --no-legend --plain --no-pager 2>/dev/null"

        ' Letters, digits and the few symbols systemd allows in unit names. No quotes, spaces or shell characters.
        Private ReadOnly UnitPattern As New Regex("^[A-Za-z0-9@._:\-\\]{1,200}\.service$", RegexOptions.CultureInvariant)

        Public Function IsValidUnitName(name As String) As Boolean
            Return Not String.IsNullOrEmpty(name) AndAlso UnitPattern.IsMatch(name)
        End Function

        Public Function ParseUnits(text As String) As List(Of ServiceUnit)
            Dim list As New List(Of ServiceUnit)
            For Each raw In (If(text, "")).Replace(vbCr, "").Split(ControlChars.Lf)
                Dim l = MetricsParser.CleanBullet(raw)
                Dim t = MetricsParser.Tokens(l)
                If t.Length < 4 OrElse Not t(0).EndsWith(".service", StringComparison.Ordinal) Then Continue For
                list.Add(New ServiceUnit With {
                    .Unit = t(0), .Load = t(1), .Active = t(2), .SubState = t(3),
                    .Description = If(t.Length > 4, String.Join(" ", t.Skip(4)), "")
                })
            Next
            Return list.OrderBy(Function(u) u.Unit, StringComparer.OrdinalIgnoreCase).ToList()
        End Function

        ''' <summary>Command for start/stop/restart. Uses sudo -n so it fails at once instead of waiting for a password.</summary>
        Public Function ActionCommand(action As ServiceAction, unit As String) As String
            If Not IsValidUnitName(unit) Then Throw New ArgumentException("Μη έγκυρο όνομα υπηρεσίας.", NameOf(unit))
            Dim verb = action.ToString().ToLowerInvariant()
            Return $"sudo -n systemctl {verb} -- {Quote(unit)} 2>&1"
        End Function

        Public Function LogsCommand(unit As String, lines As Integer) As String
            If Not IsValidUnitName(unit) Then Throw New ArgumentException("Μη έγκυρο όνομα υπηρεσίας.", NameOf(unit))
            Dim n = Math.Max(10, Math.Min(2000, lines))
            Dim q = Quote(unit)
            Return $"(sudo -n journalctl -u {q} -n {n} --no-pager -o short-iso 2>/dev/null || journalctl -u {q} -n {n} --no-pager -o short-iso) 2>&1"
        End Function

        ''' <summary>Single-quote for sh. Safe for any text.</summary>
        Public Function Quote(s As String) As String
            Return "'" & s.Replace("'", "'\''") & "'"
        End Function

    End Module

End Namespace
