Option Strict On
Option Explicit On

Namespace Core

    ''' <summary>What the server has for a graphical desktop (XFCE/GNOME + xrdp).</summary>
    Public Class DesktopInfo
        Public Property Sessions As New List(Of String)
        Public Property XrdpInstalled As Boolean
        Public Property XrdpActive As Boolean
        Public Property ListenAddresses As New List(Of String)

        ''' <summary>A desktop session is installed. (systemctl get-default is not used: Ubuntu cloud images say graphical.target without any desktop.)</summary>
        Public ReadOnly Property HasDesktop As Boolean
            Get
                Return Sessions.Count > 0
            End Get
        End Property

        Public ReadOnly Property Ready As Boolean
            Get
                Return HasDesktop AndAlso XrdpInstalled AndAlso XrdpActive
            End Get
        End Property

        ''' <summary>xrdp listens on an address other than localhost, i.e. reachable from the internet if the firewall allows.</summary>
        Public ReadOnly Property ExposedToNetwork As Boolean
            Get
                Return ListenAddresses.Any(Function(a) Not (a.StartsWith("127.", StringComparison.Ordinal) OrElse
                                                            a.StartsWith("[::1]", StringComparison.Ordinal) OrElse
                                                            a.StartsWith("::1:", StringComparison.Ordinal)))
            End Get
        End Property

        Public ReadOnly Property DesktopName As String
            Get
                If Sessions.Count = 0 Then Return ""
                Dim names = Sessions.Select(AddressOf PrettyName).Distinct().ToList()
                Return String.Join(", ", names)
            End Get
        End Property

        Private Shared Function PrettyName(session As String) As String
            Dim s = session.ToLowerInvariant()
            If s.Contains("xfce") Then Return "XFCE"
            If s.Contains("gnome") OrElse s.StartsWith("ubuntu", StringComparison.Ordinal) Then Return "GNOME"
            If s.Contains("plasma") OrElse s.Contains("kde") Then Return "KDE"
            If s.Contains("mate") Then Return "MATE"
            If s.Contains("lxqt") Then Return "LXQt"
            If s.Contains("lxde") Then Return "LXDE"
            If s.Contains("cinnamon") Then Return "Cinnamon"
            Return session
        End Function

        Public Function Summary() As String
            If Not HasDesktop Then Return "Desktop: δεν υπάρχει"
            Dim t = "Desktop: " & DesktopName
            If Not XrdpInstalled Then
                t &= " (χωρίς xrdp)"
            ElseIf Not XrdpActive Then
                t &= " (xrdp σταματημένο)"
            Else
                t &= If(ExposedToNetwork, " (xrdp ανοιχτό στο δίκτυο!)", " (xrdp μόνο τοπικά)")
            End If
            Return t
        End Function
    End Class

    Public Module Desktop

        Public Const RdpPort As Integer = 3389

        Public Const DetectCommand As String =
            "export LC_ALL=C; " &
            "echo '##SESSIONS'; ls -1 /usr/share/xsessions/ 2>/dev/null; " &
            "echo '##XRDP'; dpkg-query -W -f='${Status}\n' xrdp 2>/dev/null; " &
            "echo '##ACTIVE'; systemctl is-active xrdp 2>/dev/null; " &
            "echo '##LISTEN'; ss -Hltn 2>/dev/null | awk '$4 ~ /:3389$/ {print $4}'; " &
            "echo '##END'"

        Public Function Parse(text As String) As DesktopInfo
            Dim sec = MetricsParser.SplitSections(text)
            Dim d As New DesktopInfo
            Dim lines As List(Of String) = Nothing
            If sec.TryGetValue("SESSIONS", lines) Then
                For Each l In lines
                    Dim f = l.Trim()
                    If f.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase) Then d.Sessions.Add(f.Substring(0, f.Length - 8))
                Next
            End If
            If sec.TryGetValue("XRDP", lines) Then d.XrdpInstalled = lines.Any(Function(l) l.Contains("install ok installed"))
            If sec.TryGetValue("ACTIVE", lines) Then d.XrdpActive = lines.Any(Function(l) l.Trim() = "active")
            If sec.TryGetValue("LISTEN", lines) Then d.ListenAddresses.AddRange(lines.Select(Function(l) l.Trim()).Where(Function(l) l.Length > 0))
            Return d
        End Function

        ''' <summary>
        ''' Installs XFCE + xrdp on Ubuntu/Debian. xrdp is set to listen on 127.0.0.1 only:
        ''' the desktop is reached through the SSH tunnel, never directly from the internet.
        ''' </summary>
        ''' <param name="user">Linux user that will log in to the desktop.</param>
        ''' <param name="newPassword">New password for that user, or Nothing to keep the current one.</param>
        Public Function InstallScript(user As String, newPassword As String) As String
            Dim sb As New Text.StringBuilder()
            sb.AppendLine("set -e")
            sb.AppendLine("export DEBIAN_FRONTEND=noninteractive")
            sb.AppendLine("echo '>> Ενημέρωση λίστας πακέτων'")
            sb.AppendLine("sudo -n apt-get -o DPkg::Lock::Timeout=300 update")
            sb.AppendLine("echo '>> Εγκατάσταση XFCE και xrdp (μπορεί να πάρει μερικά λεπτά)'")
            sb.AppendLine("sudo -n apt-get -o DPkg::Lock::Timeout=300 install -y --no-install-recommends xfce4 xfce4-terminal xfce4-taskmanager mousepad dbus-x11 xfonts-base xorgxrdp xrdp")
            sb.AppendLine("echo xfce4-session > ""$HOME/.xsession""")
            sb.AppendLine("echo '>> Το xrdp ακούει μόνο τοπικά (127.0.0.1), όχι στο internet'")
            ' Only the first port= line (the [Globals] one); session sections have their own port=-1.
            sb.AppendLine("sudo -n sed -i -E '0,/^port=/s|^port=.*|port=tcp://127.0.0.1:3389|' /etc/xrdp/xrdp.ini")
            sb.AppendLine("sudo -n adduser xrdp ssl-cert >/dev/null 2>&1 || true")
            If newPassword IsNot Nothing Then
                sb.AppendLine("echo '>> Ορισμός κωδικού για τον χρήστη " & user.Replace("'", "") & "'")
                ' printf is a shell builtin: the password never appears in the process list.
                sb.AppendLine("printf '%s\n' " & Services.Quote(user & ":" & newPassword) & " | sudo -n chpasswd")
            End If
            sb.AppendLine("sudo -n systemctl enable xrdp >/dev/null 2>&1")
            sb.AppendLine("sudo -n systemctl restart xrdp")
            sb.AppendLine("echo '>> Έτοιμο. Πατήστε «Επιφάνεια εργασίας».'")
            Return sb.ToString()
        End Function

        ''' <summary>Fixes an xrdp that listens on all addresses (installed by hand) so it listens on localhost only.</summary>
        Public Const LocalOnlyFixScript As String =
            "set -e; sudo -n sed -i -E '0,/^port=/s|^port=.*|port=tcp://127.0.0.1:3389|' /etc/xrdp/xrdp.ini && sudo -n systemctl restart xrdp && echo '>> Το xrdp ακούει πλέον μόνο τοπικά.'"

        Public Const StartXrdpCommand As String = "sudo -n systemctl enable --now xrdp 2>&1"

        ''' <summary>Returns an error message, or Nothing if the password can be used.</summary>
        Public Function CheckPassword(pw As String, confirm As String) As String
            If String.IsNullOrEmpty(pw) Then Return "Γράψτε κωδικό."
            If pw.Length < 8 Then Return "Ο κωδικός πρέπει να έχει τουλάχιστον 8 χαρακτήρες."
            If pw.IndexOfAny({ControlChars.Cr, ControlChars.Lf, ControlChars.NullChar}) >= 0 Then Return "Ο κωδικός δεν μπορεί να έχει αλλαγές γραμμής."
            If pw <> confirm Then Return "Οι δύο κωδικοί δεν είναι ίδιοι."
            Return Nothing
        End Function

    End Module

End Namespace
