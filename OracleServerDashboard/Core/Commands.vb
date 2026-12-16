Option Strict On
Option Explicit On

Imports System.Text.RegularExpressions

Namespace Core

    ''' <summary>Builds what the Commands page sends, and spots commands that deserve a second look.</summary>
    Public Module Commands

        Private ReadOnly Ansi As New Regex("\x1B(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(\x07|\x1B\\)|[@-Z\\-_])", RegexOptions.Compiled)

        Private ReadOnly Dangerous As (Pattern As Regex, Reason As String)() = {
            (New Regex("\brm\s+(-\S*\s+)*-\S*[rR]\S*", RegexOptions.Compiled), "σβήνει φακέλους με όλο τους το περιεχόμενο"),
            (New Regex("\b(reboot|poweroff|halt)\b", RegexOptions.Compiled), "κάνει επανεκκίνηση ή σβήνει τον server"),
            (New Regex("\bshutdown\b", RegexOptions.Compiled), "σβήνει ή κάνει επανεκκίνηση τον server"),
            (New Regex("\binit\s+[06]\b", RegexOptions.Compiled), "σβήνει ή κάνει επανεκκίνηση τον server"),
            (New Regex("\bmkfs(\.\w+)?\b", RegexOptions.Compiled), "φορμάρει δίσκο"),
            (New Regex("\bdd\b.*\bof=/dev/", RegexOptions.Compiled), "γράφει απευθείας σε δίσκο"),
            (New Regex(">\s*/dev/(sd|nvme|vd|xvd)", RegexOptions.Compiled), "γράφει απευθείας σε δίσκο"),
            (New Regex("\b(fdisk|parted|wipefs)\b", RegexOptions.Compiled), "αλλάζει τα partitions του δίσκου"),
            (New Regex("\bsystemctl\s+(stop|disable|mask)\s+(ssh|sshd)(\.service)?\b", RegexOptions.Compiled), "σταματά το SSH και θα χάσετε την πρόσβαση"),
            (New Regex("\b(iptables|ip6tables)\s+(-F|--flush|-P\s+INPUT\s+DROP)", RegexOptions.Compiled), "αλλάζει το firewall και μπορεί να κόψει την πρόσβαση"),
            (New Regex("\bufw\s+(enable|reset|default\s+deny)", RegexOptions.Compiled), "αλλάζει το firewall και μπορεί να κόψει την πρόσβαση"),
            (New Regex("\b(userdel|deluser)\b", RegexOptions.Compiled), "διαγράφει χρήστη"),
            (New Regex("\bchmod\s+(-R\s+)?[0-7]*\s+/(\s|$)", RegexOptions.Compiled), "αλλάζει δικαιώματα σε όλο το σύστημα"),
            (New Regex("\bchown\s+-R\s+\S+\s+/(\s|$)", RegexOptions.Compiled), "αλλάζει ιδιοκτήτη σε όλο το σύστημα"),
            (New Regex(":\(\)\s*\{", RegexOptions.Compiled), "μπλοκάρει τον server (fork bomb)")
        }

        ''' <summary>Why the command is risky, or Nothing.</summary>
        Public Function DangerReason(command As String) As String
            If String.IsNullOrWhiteSpace(command) Then Return Nothing
            For Each d In Dangerous
                If d.Pattern.IsMatch(command) Then Return d.Reason
            Next
            Return Nothing
        End Function

        ''' <summary>Runs a command in the remembered folder. Output and errors come back together, without colours or prompts.</summary>
        Public Function BuildRun(cwd As String, command As String) As String
            Return "export TERM=dumb DEBIAN_FRONTEND=noninteractive SYSTEMD_PAGER= PAGER=cat; " &
                   CdPart(cwd) & vbLf &
                   "(" & vbLf & command & vbLf & ") 2>&1 </dev/null"
        End Function

        ''' <summary>
        ''' "cd somewhere" can't be remembered by the shell (each command runs in a new one),
        ''' so the app asks the server for the resulting folder and keeps it.
        ''' Returns Nothing when the command is not a plain cd.
        ''' </summary>
        Public Function BuildCd(cwd As String, command As String) As String
            Dim c = command.Trim()
            If Not (c = "cd" OrElse c.StartsWith("cd ", StringComparison.Ordinal)) Then Return Nothing
            If c.IndexOfAny({";"c, "&"c, "|"c, ControlChars.Lf}) >= 0 Then Return Nothing
            Dim target = c.Substring(2).Trim()
            Return CdPart(cwd) & " && " & If(target.Length = 0, "cd", "cd " & target) & " 2>&1 && pwd"
        End Function

        Private Function CdPart(cwd As String) As String
            If String.IsNullOrEmpty(cwd) Then Return "cd"
            Return "cd " & Services.Quote(cwd) & " 2>/dev/null || cd"
        End Function

        Public Function StripAnsi(text As String) As String
            If String.IsNullOrEmpty(text) Then Return ""
            Return Ansi.Replace(text, "")
        End Function

        ''' <summary>Short folder name for the prompt: ~ for home.</summary>
        Public Function PromptPath(cwd As String, user As String) As String
            If String.IsNullOrEmpty(cwd) Then Return "~"
            Dim home = If(user = "root", "/root", "/home/" & user)
            If cwd = home Then Return "~"
            If cwd.StartsWith(home & "/", StringComparison.Ordinal) Then Return "~" & cwd.Substring(home.Length)
            Return cwd
        End Function

        ''' <summary>One line for OpenSSH's known_hosts file.</summary>
        Public Function KnownHostsLine(host As String, port As Integer, algorithm As String, keyBase64 As String) As String
            Dim h = host.Trim()
            Dim name = If(port = 22, h, $"[{h}]:{port}")
            Return $"{name} {algorithm} {keyBase64}"
        End Function

    End Module

    ''' <summary>Paths on the Linux server (always forward slashes).</summary>
    Public Module RemotePath

        Public Function Join(dir As String, name As String) As String
            If String.IsNullOrEmpty(dir) OrElse dir = "/" Then Return "/" & name
            Return dir.TrimEnd("/"c) & "/" & name
        End Function

        Public Function Parent(path As String) As String
            If String.IsNullOrEmpty(path) OrElse path = "/" Then Return "/"
            Dim p = path.TrimEnd("/"c)
            Dim i = p.LastIndexOf("/"c)
            If i <= 0 Then Return "/"
            Return p.Substring(0, i)
        End Function

        Public Function IsValidName(name As String) As Boolean
            If String.IsNullOrWhiteSpace(name) Then Return False
            If name = "." OrElse name = ".." Then Return False
            Return name.IndexOfAny({"/"c, ControlChars.NullChar}) < 0
        End Function

        ''' <summary>Breadcrumb parts: "/home/ubuntu" → "/", "/home", "/home/ubuntu".</summary>
        Public Function Crumbs(path As String) As List(Of (Name As String, Path As String))
            Dim list As New List(Of (Name As String, Path As String)) From {("/", "/")}
            Dim acc = ""
            For Each part In (If(path, "")).Split("/"c, StringSplitOptions.RemoveEmptyEntries)
                acc &= "/" & part
                list.Add((part, acc))
            Next
            Return list
        End Function

    End Module

End Namespace
