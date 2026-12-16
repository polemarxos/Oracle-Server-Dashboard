Option Strict On
Option Explicit On

Namespace Core

    Public Class AlertEvent
        Public Property Key As String = ""
        Public Property Title As String = ""
        Public Property Message As String = ""
        ''' <summary>True when the problem starts, False when it is over.</summary>
        Public Property IsProblem As Boolean
    End Class

    ''' <summary>
    ''' Decides when to notify. An alert fires once when a problem starts and once when it is over,
    ''' never on every poll. Short spikes are ignored (CPU must stay high for several polls).
    ''' </summary>
    Public Class AlertEvaluator

        Public Const OfflineAfterFailures As Integer = 2
        Public Const CpuSustainedPolls As Integer = 3
        Public Const RamSustainedPolls As Integer = 2
        Public Const Hysteresis As Double = 5

        Private ReadOnly _active As New HashSet(Of String)(StringComparer.Ordinal)
        Private _failures As Integer
        Private _cpuHigh As Integer
        Private _ramHigh As Integer

        Public ReadOnly Property ActiveAlerts As IReadOnlyCollection(Of String)
            Get
                Return _active
            End Get
        End Property

        Public Sub Reset()
            _active.Clear() : _failures = 0 : _cpuHigh = 0 : _ramHigh = 0
        End Sub

        Public Function PollFailed(p As ServerProfile, reason As String) As List(Of AlertEvent)
            Dim ev As New List(Of AlertEvent)
            _failures += 1
            If p.AlertWhenOffline AndAlso _failures >= OfflineAfterFailures Then
                Raise(ev, "offline", $"{p.Name}: εκτός σύνδεσης", $"Ο server δεν απαντά. {reason}".Trim())
            End If
            Return ev
        End Function

        Public Function PollSucceeded(p As ServerProfile, s As Snapshot, r As Rates) As List(Of AlertEvent)
            Dim ev As New List(Of AlertEvent)
            _failures = 0
            Clear(ev, "offline", $"{p.Name}: ξανά online", "Ο server απαντά κανονικά.")

            ' CPU (needs a rate, so it only counts once we have two snapshots)
            If r IsNot Nothing Then
                If r.CpuPercent >= p.CpuAlertPercent Then
                    _cpuHigh += 1
                    If _cpuHigh >= CpuSustainedPolls Then
                        Raise(ev, "cpu", $"{p.Name}: υψηλή CPU", $"CPU {r.CpuPercent:0}% (όριο {p.CpuAlertPercent}%).")
                    End If
                Else
                    _cpuHigh = 0
                    If r.CpuPercent < p.CpuAlertPercent - Hysteresis Then
                        Clear(ev, "cpu", $"{p.Name}: CPU εντάξει", $"CPU {r.CpuPercent:0}%.")
                    End If
                End If
            End If

            ' RAM
            Dim ram = s.RamPercent
            If ram >= p.RamAlertPercent Then
                _ramHigh += 1
                If _ramHigh >= RamSustainedPolls Then
                    Raise(ev, "ram", $"{p.Name}: υψηλή μνήμη", $"RAM {ram:0}% (όριο {p.RamAlertPercent}%).")
                End If
            Else
                _ramHigh = 0
                If ram < p.RamAlertPercent - Hysteresis Then Clear(ev, "ram", $"{p.Name}: μνήμη εντάξει", $"RAM {ram:0}%.")
            End If

            ' Disks, one alert per mount point
            Dim seenDisks As New HashSet(Of String)(StringComparer.Ordinal)
            For Each d In s.Disks
                Dim key = "disk:" & d.Mount
                seenDisks.Add(key)
                If d.UsedPercent >= p.DiskAlertPercent Then
                    Raise(ev, key, $"{p.Name}: δίσκος γεμίζει", $"{d.Mount}: {d.UsedPercent:0}% (όριο {p.DiskAlertPercent}%).")
                ElseIf d.UsedPercent < p.DiskAlertPercent - Hysteresis Then
                    Clear(ev, key, $"{p.Name}: δίσκος εντάξει", $"{d.Mount}: {d.UsedPercent:0}%.")
                End If
            Next
            ClearMissing(ev, "disk:", seenDisks)

            ' Failed systemd services, one alert per service
            Dim seenUnits As New HashSet(Of String)(StringComparer.Ordinal)
            If p.AlertOnFailedServices Then
                For Each u In s.FailedUnits
                    Dim key = "unit:" & u
                    seenUnits.Add(key)
                    Raise(ev, key, $"{p.Name}: υπηρεσία απέτυχε", $"{u} είναι σε κατάσταση failed.")
                Next
            End If
            ClearMissing(ev, "unit:", seenUnits, $"{p.Name}: υπηρεσία εντάξει", "{0} δεν είναι πια failed.")

            Return ev
        End Function

        Private Sub Raise(ev As List(Of AlertEvent), key As String, title As String, msg As String)
            If _active.Add(key) Then ev.Add(New AlertEvent With {.Key = key, .Title = title, .Message = msg, .IsProblem = True})
        End Sub

        Private Sub Clear(ev As List(Of AlertEvent), key As String, title As String, msg As String)
            If _active.Remove(key) Then ev.Add(New AlertEvent With {.Key = key, .Title = title, .Message = msg, .IsProblem = False})
        End Sub

        Private Sub ClearMissing(ev As List(Of AlertEvent), prefix As String, seen As HashSet(Of String),
                                 Optional title As String = Nothing, Optional msgFormat As String = Nothing)
            Dim gone = _active.Where(Function(k) k.StartsWith(prefix, StringComparison.Ordinal) AndAlso Not seen.Contains(k)).ToList()
            For Each k In gone
                _active.Remove(k)
                If title IsNot Nothing Then
                    ev.Add(New AlertEvent With {.Key = k, .Title = title,
                           .Message = String.Format(msgFormat, k.Substring(prefix.Length)), .IsProblem = False})
                End If
            Next
        End Sub

    End Class

End Namespace
