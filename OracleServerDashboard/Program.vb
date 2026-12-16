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

    Public Function AppIcon() As Icon
        Using s = GetType(Program).Assembly.GetManifestResourceStream("app.ico")
            If s Is Nothing Then Return SystemIcons.Application
            Return New Icon(s)
        End Using
    End Function

End Module
