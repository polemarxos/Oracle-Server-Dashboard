Option Strict On
Option Explicit On

Namespace Core

    Public Enum AuthMode
        PrivateKey = 0
        Password = 1
    End Enum

    ''' <summary>One server the user watches. Saved in profiles.json (secrets are encrypted by the UI layer).</summary>
    Public Class ServerProfile
        Public Property Name As String = "Νέος server"
        Public Property Host As String = ""
        Public Property Port As Integer = 22
        Public Property User As String = "ubuntu"
        Public Property Auth As AuthMode = AuthMode.PrivateKey
        Public Property KeyPath As String = ""
        ''' <summary>Encrypted password or key passphrase (DPAPI, current Windows user). Empty if none.</summary>
        Public Property ProtectedSecret As String = ""
        ''' <summary>SHA256 fingerprint of the server's host key, saved on first connect (trust on first use).</summary>
        Public Property HostKeySha256 As String = ""
        Public Property PollSeconds As Integer = 5
        Public Property CpuAlertPercent As Integer = 90
        Public Property RamAlertPercent As Integer = 90
        Public Property DiskAlertPercent As Integer = 90
        Public Property AlertOnFailedServices As Boolean = True
        Public Property AlertWhenOffline As Boolean = True
        ''' <summary>Server host key itself (for the Windows ssh terminal's known_hosts). Saved with the fingerprint.</summary>
        Public Property HostKeyAlgorithm As String = ""
        Public Property HostKeyBase64 As String = ""
        ''' <summary>Saved commands shown as buttons on the Commands page.</summary>
        Public Property QuickCommands As New List(Of QuickCommand)

        Public Overrides Function ToString() As String
            Return Name
        End Function

        Public Function Clone() As ServerProfile
            Dim c = DirectCast(MemberwiseClone(), ServerProfile)
            c.QuickCommands = (If(QuickCommands, New List(Of QuickCommand))).
                Select(Function(q) New QuickCommand With {.Name = q.Name, .Command = q.Command}).ToList()
            Return c
        End Function
    End Class

    Public Class QuickCommand
        Public Property Name As String = ""
        Public Property Command As String = ""
    End Class

    Public Class DiskInfo
        Public Property Mount As String = ""
        Public Property Device As String = ""
        Public Property SizeBytes As Long
        Public Property UsedBytes As Long
        Public Property AvailBytes As Long

        Public ReadOnly Property UsedPercent As Double
            Get
                Dim denom = UsedBytes + AvailBytes
                If denom <= 0 Then Return 0
                Return UsedBytes * 100.0 / denom
            End Get
        End Property
    End Class

    ''' <summary>Raw values read from the server in one poll.</summary>
    Public Class Snapshot
        Public Property TakenAt As DateTime = DateTime.Now
        Public Property CpuTotal As Long
        Public Property CpuIdle As Long
        Public Property CpuCores As Integer
        Public Property MemTotalKb As Long
        Public Property MemAvailableKb As Long
        Public Property SwapTotalKb As Long
        Public Property SwapFreeKb As Long
        Public Property UptimeSeconds As Double
        Public Property Load1 As Double
        Public Property Load5 As Double
        Public Property Load15 As Double
        Public Property Disks As New List(Of DiskInfo)
        Public Property NetRxBytes As Long
        Public Property NetTxBytes As Long
        Public Property Hostname As String = ""
        Public Property Kernel As String = ""
        Public Property OsName As String = ""
        Public Property FailedUnits As New List(Of String)

        Public ReadOnly Property RamPercent As Double
            Get
                If MemTotalKb <= 0 Then Return 0
                Return (MemTotalKb - MemAvailableKb) * 100.0 / MemTotalKb
            End Get
        End Property

        Public ReadOnly Property SwapPercent As Double
            Get
                If SwapTotalKb <= 0 Then Return 0
                Return (SwapTotalKb - SwapFreeKb) * 100.0 / SwapTotalKb
            End Get
        End Property

        Public ReadOnly Property MaxDiskPercent As Double
            Get
                If Disks.Count = 0 Then Return 0
                Return Disks.Max(Function(d) d.UsedPercent)
            End Get
        End Property
    End Class

    ''' <summary>Values that need two snapshots (CPU %, network speed).</summary>
    Public Class Rates
        Public Property CpuPercent As Double
        Public Property RxBytesPerSec As Double
        Public Property TxBytesPerSec As Double
    End Class

    Public Class ServiceUnit
        Public Property Unit As String = ""
        Public Property Load As String = ""
        Public Property Active As String = ""
        Public Property SubState As String = ""
        Public Property Description As String = ""
    End Class

End Namespace
