Option Strict On
Option Explicit On

Imports System.Globalization
Imports System.Text.Json
Imports System.Text.RegularExpressions

Namespace Core

    Public Class BlockDevice
        Public Property Name As String = ""
        Public Property SizeBytes As Long
        Public Property Model As String = ""
        Public Property Rotational As Boolean
        Public Property Transport As String = ""

        Public ReadOnly Property Kind As String
            Get
                If Name.StartsWith("nvme", StringComparison.Ordinal) Then Return "NVMe"
                If Rotational Then Return If(Model.Contains("BlockVolume", StringComparison.OrdinalIgnoreCase), "Δίσκος δικτύου", "HDD / δίσκος δικτύου")
                Return "SSD"
            End Get
        End Property
    End Class

    Public Class NetInterface
        Public Property Name As String = ""
        Public Property State As String = ""
        Public Property Mac As String = ""
        Public Property Addresses As New List(Of String)
        ''' <summary>Mbit/s, 0 if the system doesn't say (common on VMs).</summary>
        Public Property SpeedMbps As Integer
    End Class

    ''' <summary>Hardware of the server, read once (it doesn't change while running).</summary>
    Public Class HardwareInfo
        Public Property Cpu As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
        Public Property Dmi As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
        Public Property Virtualization As String = ""
        Public Property MemTotalKb As Long
        Public Property SwapTotalKb As Long
        Public Property Disks As New List(Of BlockDevice)
        Public Property Network As New List(Of NetInterface)
        Public Property Gpus As New List(Of String)
        ' Oracle Cloud instance metadata (empty on other clouds)
        Public Property OciShape As String = ""
        Public Property OciOcpus As Double
        Public Property OciMemoryGb As Double
        Public Property OciBandwidthGbps As Double
        Public Property OciRegion As String = ""
        Public Property OciAvailabilityDomain As String = ""
        Public Property OciCreated As String = ""

        Public Function CpuValue(key As String) As String
            Dim v As String = Nothing
            Return If(Cpu.TryGetValue(key, v), v, "")
        End Function

        Public ReadOnly Property CpuModel As String
            Get
                Dim m = CpuValue("Model name")
                If m.Length = 0 OrElse m = "-" Then
                    ' ARM servers (Oracle Ampere) often report only the vendor
                    Dim vendor = CpuValue("Vendor ID")
                    If vendor = "ARM" OrElse vendor.Length = 0 Then
                        m = If(CpuValue("BIOS Model name").Length > 0, CpuValue("BIOS Model name"), vendor)
                    End If
                End If
                Return m
            End Get
        End Property

        Public ReadOnly Property Threads As Integer
            Get
                Dim n As Integer
                Integer.TryParse(CpuValue("CPU(s)"), n)
                Return n
            End Get
        End Property

        Public ReadOnly Property IsOracleCloud As Boolean
            Get
                Return OciShape.Length > 0
            End Get
        End Property
    End Class

    Public Module Hardware

        Public Const Command As String =
            "export LC_ALL=C; " &
            "echo '##LSCPU'; lscpu 2>/dev/null; " &
            "echo '##MEM'; grep -E '^(MemTotal|SwapTotal):' /proc/meminfo; " &
            "echo '##DMI'; for f in sys_vendor product_name product_version bios_vendor bios_version board_vendor board_name; do printf '%s=%s\n' ""$f"" ""$(cat /sys/class/dmi/id/$f 2>/dev/null)""; done; " &
            "echo '##VIRT'; systemd-detect-virt 2>/dev/null; " &
            "echo '##LSBLK'; lsblk -b -d -n -P -o NAME,SIZE,MODEL,ROTA,TYPE,TRAN 2>/dev/null; " &
            "echo '##LINK'; ip -br link 2>/dev/null; " &
            "echo '##ADDR'; ip -br addr 2>/dev/null; " &
            "echo '##SPEED'; for i in /sys/class/net/*; do printf '%s %s\n' ""${i##*/}"" ""$(cat $i/speed 2>/dev/null)""; done; " &
            "echo '##GPU'; lspci 2>/dev/null | grep -Ei 'vga|3d controller|display' ; " &
            "echo '##OCI'; curl -s -m 2 -H 'Authorization: Bearer Oracle' http://169.254.169.254/opc/v2/instance/ 2>/dev/null | tr -d '\n'; echo; " &
            "echo '##END'"

        Private ReadOnly LsblkPair As New Regex("([A-Z]+)=""([^""]*)""", RegexOptions.Compiled)

        Public Function Parse(text As String) As HardwareInfo
            Dim sec = MetricsParser.SplitSections(text)
            If Not sec.ContainsKey("END") Then Throw New FormatException("Η απάντηση του server ήταν ελλιπής.")
            Dim h As New HardwareInfo
            Dim lines As List(Of String) = Nothing

            If sec.TryGetValue("LSCPU", lines) Then
                For Each l In lines
                    Dim i = l.IndexOf(":"c)
                    If i <= 0 Then Continue For
                    Dim key = l.Substring(0, i).Trim()
                    If Not h.Cpu.ContainsKey(key) Then h.Cpu(key) = l.Substring(i + 1).Trim()
                Next
            End If

            If sec.TryGetValue("MEM", lines) Then
                For Each l In lines
                    Dim t = MetricsParser.Tokens(l)
                    If t.Length < 2 Then Continue For
                    Dim v As Long
                    Long.TryParse(t(1), v)
                    If t(0) = "MemTotal:" Then h.MemTotalKb = v
                    If t(0) = "SwapTotal:" Then h.SwapTotalKb = v
                Next
            End If

            If sec.TryGetValue("DMI", lines) Then
                For Each l In lines
                    Dim i = l.IndexOf("="c)
                    If i <= 0 Then Continue For
                    Dim v = l.Substring(i + 1).Trim()
                    If v.Length > 0 Then h.Dmi(l.Substring(0, i).Trim()) = v
                Next
            End If

            If sec.TryGetValue("VIRT", lines) AndAlso lines.Count > 0 Then h.Virtualization = lines(0).Trim()

            If sec.TryGetValue("LSBLK", lines) Then
                For Each l In lines
                    Dim f As New Dictionary(Of String, String)(StringComparer.Ordinal)
                    For Each m As Match In LsblkPair.Matches(l)
                        f(m.Groups(1).Value) = m.Groups(2).Value
                    Next
                    Dim type As String = Nothing
                    If Not f.TryGetValue("TYPE", type) OrElse type <> "disk" Then Continue For
                    Dim size As Long
                    Long.TryParse(Get_(f, "SIZE"), size)
                    h.Disks.Add(New BlockDevice With {
                        .Name = Get_(f, "NAME"), .SizeBytes = size, .Model = Get_(f, "MODEL").Trim(),
                        .Rotational = Get_(f, "ROTA") = "1", .Transport = Get_(f, "TRAN")})
                Next
            End If

            Dim byName As New Dictionary(Of String, NetInterface)(StringComparer.Ordinal)
            If sec.TryGetValue("LINK", lines) Then
                For Each l In lines
                    Dim t = MetricsParser.Tokens(l)
                    If t.Length < 2 OrElse t(0) = "lo" Then Continue For
                    Dim name = t(0).Split("@"c)(0)
                    byName(name) = New NetInterface With {.Name = name, .State = t(1), .Mac = If(t.Length > 2 AndAlso t(2).Contains(":"c), t(2), "")}
                Next
            End If
            If sec.TryGetValue("ADDR", lines) Then
                For Each l In lines
                    Dim t = MetricsParser.Tokens(l)
                    If t.Length < 3 Then Continue For
                    Dim n As NetInterface = Nothing
                    If byName.TryGetValue(t(0).Split("@"c)(0), n) Then n.Addresses.AddRange(t.Skip(2).Where(Function(a) Not a.StartsWith("fe80:", StringComparison.OrdinalIgnoreCase)))
                Next
            End If
            If sec.TryGetValue("SPEED", lines) Then
                For Each l In lines
                    Dim t = MetricsParser.Tokens(l)
                    Dim n As NetInterface = Nothing
                    Dim sp As Integer
                    If t.Length >= 2 AndAlso byName.TryGetValue(t(0), n) AndAlso Integer.TryParse(t(1), sp) AndAlso sp > 0 Then n.SpeedMbps = sp
                Next
            End If
            ' Real interfaces first; docker/veth/bridges after.
            h.Network = byName.Values.OrderBy(Function(n) If(IsVirtualIf(n.Name), 1, 0)).ThenBy(Function(n) n.Name, StringComparer.Ordinal).ToList()

            If sec.TryGetValue("GPU", lines) Then h.Gpus.AddRange(lines.Select(Function(l) l.Trim()).Where(Function(l) l.Length > 0))

            If sec.TryGetValue("OCI", lines) AndAlso lines.Count > 0 Then ParseOci(String.Join("", lines), h)
            Return h
        End Function

        Public Function IsVirtualIf(name As String) As Boolean
            Return name.StartsWith("docker", StringComparison.Ordinal) OrElse name.StartsWith("veth", StringComparison.Ordinal) OrElse
                   name.StartsWith("br-", StringComparison.Ordinal) OrElse name.StartsWith("virbr", StringComparison.Ordinal) OrElse
                   name.StartsWith("tun", StringComparison.Ordinal) OrElse name.StartsWith("wg", StringComparison.Ordinal) OrElse
                   name.StartsWith("tailscale", StringComparison.Ordinal)
        End Function

        Private Sub ParseOci(json As String, h As HardwareInfo)
            Dim t = json.Trim()
            If Not t.StartsWith("{", StringComparison.Ordinal) Then Return
            Try
                Using doc = JsonDocument.Parse(t)
                    Dim r = doc.RootElement
                    h.OciShape = Str(r, "shape")
                    h.OciRegion = Str(r, "canonicalRegionName")
                    If h.OciRegion.Length = 0 Then h.OciRegion = Str(r, "region")
                    h.OciAvailabilityDomain = Str(r, "availabilityDomain")
                    h.OciCreated = Str(r, "timeCreated")
                    Dim sc As JsonElement
                    If r.TryGetProperty("shapeConfig", sc) AndAlso sc.ValueKind = JsonValueKind.Object Then
                        h.OciOcpus = Num(sc, "ocpus")
                        h.OciMemoryGb = Num(sc, "memoryInGBs")
                        h.OciBandwidthGbps = Num(sc, "networkingBandwidthInGbps")
                    End If
                End Using
            Catch ex As JsonException
            End Try
        End Sub

        Private Function Str(e As JsonElement, name As String) As String
            Dim v As JsonElement
            If e.TryGetProperty(name, v) Then
                If v.ValueKind = JsonValueKind.String Then Return If(v.GetString(), "")
                If v.ValueKind = JsonValueKind.Number Then Return v.GetRawText()
            End If
            Return ""
        End Function

        Private Function Num(e As JsonElement, name As String) As Double
            Dim v As JsonElement
            If e.TryGetProperty(name, v) AndAlso v.ValueKind = JsonValueKind.Number Then Return v.GetDouble()
            Return 0
        End Function

        Private Function Get_(d As Dictionary(Of String, String), key As String) As String
            Dim v As String = Nothing
            Return If(d.TryGetValue(key, v), v, "")
        End Function

        ''' <summary>"VM.Standard.A1.Flex" → a short Greek explanation, or "".</summary>
        Public Function DescribeShape(shape As String) As String
            If String.IsNullOrEmpty(shape) Then Return ""
            If shape.Contains(".A1.", StringComparison.Ordinal) OrElse shape.Contains(".A2.", StringComparison.Ordinal) OrElse shape.Contains(".A4.", StringComparison.Ordinal) Then Return "Ampere ARM"
            If shape.Contains(".E2.1.Micro", StringComparison.Ordinal) Then Return "AMD, micro"
            If shape.Contains(".E", StringComparison.Ordinal) Then Return "AMD"
            If shape.Contains("Standard3", StringComparison.Ordinal) OrElse shape.Contains("Standard2", StringComparison.Ordinal) OrElse shape.Contains("Optimized3", StringComparison.Ordinal) Then Return "Intel"
            If shape.Contains("GPU", StringComparison.Ordinal) Then Return "με GPU"
            Return ""
        End Function

        Public Function FormatNumber(v As Double) As String
            Return v.ToString("0.##", CultureInfo.CurrentCulture)
        End Function

    End Module

End Namespace
