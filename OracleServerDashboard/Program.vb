Option Strict On
Option Explicit On

Imports System.Threading

Public Module Program

    <STAThread>
    Public Sub Main(args As String())
        ' After a self-update: wait for the old copy to close, then remove it.
        Updater.AfterStart(args)

        ' One copy at a time: a second start just brings the first window forward.
        Dim createdNew As Boolean
        Using mtx As New Mutex(True, "polemarxos.OracleServerDashboard", createdNew)
            If Not createdNew Then
                Using ev = EventWaitHandleFor()
                    ev.Set()
                End Using
                Return
            End If

            ' An error in a button handler (the app's or an add-on's) shows a message instead of closing the app.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException)
            AddHandler Application.ThreadException, Sub(s, e) ShowError(e.Exception)
            AddHandler TaskScheduler.UnobservedTaskException, Sub(s, e) e.SetObserved()
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2)
            Application.EnableVisualStyles()
            Application.SetCompatibleTextRenderingDefault(False)
            Application.SetColorMode(SystemColorMode.Classic)
            Application.Run(New MainForm(EventWaitHandleFor()))
        End Using
    End Sub

    Private Function EventWaitHandleFor() As EventWaitHandle
        Return New EventWaitHandle(False, EventResetMode.AutoReset, "polemarxos.OracleServerDashboard.Show")
    End Function

    Private Sub ShowError(ex As Exception)
        Dim source = If(ex.TargetSite?.DeclaringType?.Assembly?.GetName().Name, "")
        Dim fromAddon = source.Length > 0 AndAlso Not source.StartsWith("OracleServerDashboard", StringComparison.Ordinal) AndAlso
                        Not source.StartsWith("System", StringComparison.Ordinal) AndAlso Not source.StartsWith("Microsoft", StringComparison.Ordinal) AndAlso
                        Not source.StartsWith("Renci", StringComparison.Ordinal)
        MessageBox.Show(If(fromAddon, "Σφάλμα στο πρόσθετο " & source & ":", "Κάτι πήγε στραβά:") & Environment.NewLine & ex.Message &
                        Environment.NewLine & Environment.NewLine & "Η εφαρμογή συνεχίζει κανονικά.",
                        "Oracle Server Dashboard", MessageBoxButtons.OK, MessageBoxIcon.Warning)
    End Sub

    Public Function AppIcon() As Icon
        Using s = GetType(Program).Assembly.GetManifestResourceStream("app.ico")
            If s Is Nothing Then Return SystemIcons.Application
            Return New Icon(s)
        End Using
    End Function

End Module
