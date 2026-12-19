Option Strict On
Option Explicit On

Imports System.Net.Http
Imports System.Threading

''' <summary>Version of the add-on API. An add-on's addon.json says which one it was built for ("sdk").</summary>
Public NotInheritable Class AddonSdk
    Private Sub New()
    End Sub

    ''' <summary>Current API version. Raised only when something add-ons rely on changes.</summary>
    Public Const Version As Integer = 1
End Class

''' <summary>
''' The entry point of an add-on. The app creates one instance (the class needs a public constructor
''' without parameters), calls <see cref="Initialize"/>, then <see cref="CreatePages"/>.
''' Everything is called on the UI thread.
''' </summary>
Public Interface IAddon

    ''' <summary>Called once when the app starts. Keep the host: it is how the add-on talks to the server.</summary>
    Sub Initialize(host As IAddonHost)

    ''' <summary>The pages the add-on shows in the left menu, under "Πρόσθετα". Can be empty.</summary>
    Function CreatePages() As IEnumerable(Of AddonPage)

    ''' <summary>Called when the app closes. Stop timers and background work here.</summary>
    Sub Shutdown()

End Interface

''' <summary>One page of an add-on: a menu entry plus the control shown when it is selected.</summary>
Public Class AddonPage

    ''' <param name="title">Menu text and page title.</param>
    ''' <param name="content">The page body. It is docked to fill the page under the title.</param>
    ''' <param name="glyph">An icon from Segoe Fluent Icons / Segoe MDL2 Assets, e.g. Theme.IcoPuzzle.</param>
    ''' <param name="subtitle">Grey line under the title.</param>
    Public Sub New(title As String, content As Control, Optional glyph As String = Nothing, Optional subtitle As String = "")
        Me.Title = title
        Me.Content = content
        Me.Glyph = If(glyph, Theme.IcoPuzzle)
        Me.Subtitle = subtitle
    End Sub

    Public ReadOnly Property Title As String
    Public ReadOnly Property Content As Control
    Public ReadOnly Property Glyph As String
    Public ReadOnly Property Subtitle As String

    ''' <summary>Optional: called every time the page is opened (e.g. to refresh).</summary>
    Public Property Shown As Action
End Class

''' <summary>The server the app is connected to. No password or key is ever given to add-ons.</summary>
Public Class ServerInfo
    Public Property Name As String = ""
    Public Property Host As String = ""
    Public Property Port As Integer
    Public Property User As String = ""
End Class

Public Class AddonCommandResult
    Public Property ExitCode As Integer
    ''' <summary>Standard output.</summary>
    Public Property Output As String = ""
    ''' <summary>Standard error.</summary>
    Public Property [Error] As String = ""

    Public ReadOnly Property Success As Boolean
        Get
            Return ExitCode = 0
        End Get
    End Property
End Class

Public Class AddonFileInfo
    Public Property Name As String = ""
    Public Property FullPath As String = ""
    Public Property IsDirectory As Boolean
    Public Property Size As Long
    Public Property Modified As DateTime
End Class

''' <summary>
''' What the app offers to an add-on. Server methods throw <see cref="InvalidOperationException"/> when
''' no server is connected; check <see cref="IsConnected"/> or handle <see cref="ConnectionChanged"/>.
''' Long calls are asynchronous and safe to await from the UI thread.
''' </summary>
Public Interface IAddonHost

    ''' <summary>Version of Oracle Server Dashboard.</summary>
    ReadOnly Property AppVersion As Version

    ''' <summary>The add-on's id from addon.json.</summary>
    ReadOnly Property AddonId As String

    ''' <summary>Folder the add-on was installed in (read-only use: it may be replaced on update).</summary>
    ReadOnly Property AddonFolder As String

    ' ---------- connection ----------

    ReadOnly Property IsConnected As Boolean

    ''' <summary>The connected server, or Nothing.</summary>
    ReadOnly Property Server As ServerInfo

    ''' <summary>Raised on the UI thread after a server connects or disconnects.</summary>
    Event ConnectionChanged As EventHandler

    ''' <summary>Cancelled when the server disconnects. Pass it to long work tied to the connection.</summary>
    ReadOnly Property ConnectionToken As CancellationToken

    ' ---------- commands (over the app's SSH connection) ----------

    ''' <summary>Runs a shell command on the server and returns its output when it ends.</summary>
    Function RunAsync(command As String, Optional timeoutSeconds As Integer = 60, Optional ct As CancellationToken = Nothing) As Task(Of AddonCommandResult)

    ''' <summary>Runs a command and hands its output (stdout and stderr together) to <paramref name="onOutput"/> while it runs.
    ''' onOutput is called on a background thread. Returns the exit code.</summary>
    Function RunStreamingAsync(command As String, onOutput As Action(Of String), Optional ct As CancellationToken = Nothing) As Task(Of Integer)

    ''' <summary>Quotes text for the server's shell: RunAsync("cat " &amp; host.Quote(path)).</summary>
    Function Quote(text As String) As String

    ' ---------- tunnels and HTTP (reach services that listen only on the server itself) ----------

    ''' <summary>Opens (or reuses) an SSH tunnel to remoteHost:remotePort as seen from the server and returns
    ''' the local port on 127.0.0.1. Nothing is opened on the internet side. Closed at disconnect.</summary>
    Function OpenTunnelAsync(remotePort As Integer, Optional remoteHost As String = "127.0.0.1") As Task(Of Integer)

    ''' <summary>An HttpClient whose BaseAddress is http://127.0.0.1:&lt;tunnel&gt;/, i.e. the server's own port.
    ''' The caller disposes it.</summary>
    Function CreateHttpClientAsync(remotePort As Integer, Optional remoteHost As String = "127.0.0.1") As Task(Of HttpClient)

    ' ---------- files (SFTP, as the connected user) ----------

    Function ListFilesAsync(remoteDirectory As String, Optional ct As CancellationToken = Nothing) As Task(Of IReadOnlyList(Of AddonFileInfo))
    Function ReadFileAsync(remotePath As String, Optional ct As CancellationToken = Nothing) As Task(Of Byte())
    Function ReadTextAsync(remotePath As String, Optional ct As CancellationToken = Nothing) As Task(Of String)
    Function WriteFileAsync(remotePath As String, data As Byte(), Optional ct As CancellationToken = Nothing) As Task
    Function WriteTextAsync(remotePath As String, text As String, Optional ct As CancellationToken = Nothing) As Task
    ''' <summary>progress receives bytes sent so far.</summary>
    Function UploadFileAsync(localPath As String, remotePath As String, Optional progress As IProgress(Of Long) = Nothing, Optional ct As CancellationToken = Nothing) As Task
    ''' <summary>progress receives bytes received so far.</summary>
    Function DownloadFileAsync(remotePath As String, localPath As String, Optional progress As IProgress(Of Long) = Nothing, Optional ct As CancellationToken = Nothing) As Task

    ' ---------- settings (saved on this PC, per add-on) ----------

    Function GetSetting(key As String, Optional defaultValue As String = Nothing) As String
    Sub SetSetting(key As String, value As String)
    ''' <summary>Like a setting, but encrypted for the current Windows user (tokens, passwords).</summary>
    Function GetSecret(key As String) As String
    Sub SetSecret(key As String, value As String)
    ''' <summary>Writes settings and secrets to disk. Nothing is written until this is called.</summary>
    Sub SaveSettings()

    ' ---------- user interface ----------

    ''' <summary>Adds an entry to the app's Ειδοποιήσεις page and shows a Windows notification.</summary>
    Sub Notify(title As String, message As String, Optional isProblem As Boolean = False)

    ''' <summary>Brings one of this add-on's pages to the front.</summary>
    Sub ShowPage(page As AddonPage)

End Interface
