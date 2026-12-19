Option Strict On
Option Explicit On

Imports System.IO
Imports System.IO.Compression
Imports System.Net.Http
Imports System.Reflection
Imports System.Runtime.Loader
Imports System.Text.Json
Imports System.Threading
Imports OracleServerDashboard.Core

''' <summary>What the add-on host needs from the main window.</summary>
Public Interface IAddonEnvironment
    ReadOnly Property Session As SshSession
    ReadOnly Property Profile As ServerProfile
    ReadOnly Property ConnectionToken As CancellationToken
    ReadOnly Property UiControl As Control
    Sub NotifyFromAddon(addonName As String, title As String, message As String, isProblem As Boolean)
    Sub ShowAddonPage(page As AddonPage)
End Interface

''' <summary>One add-on folder and what happened when it was loaded.</summary>
Public Class AddonEntry
    Public Property Manifest As AddonManifest
    Public Property Folder As String = ""
    Public Property Enabled As Boolean = True
    Public Property Instance As IAddon
    Public Property Host As AddonHost
    Public Property Pages As New List(Of AddonPage)
    ''' <summary>Why it isn't running (bad manifest, needs newer app, load error), or Nothing.</summary>
    Public Property Problem As String
    Public Property PendingRemove As Boolean
    Public Property PendingUpdate As Boolean

    Public ReadOnly Property Loaded As Boolean
        Get
            Return Instance IsNot Nothing
        End Get
    End Property

    Public ReadOnly Property DisplayName As String
        Get
            Return If(Manifest IsNot Nothing, Manifest.Name, Path.GetFileName(Folder))
        End Get
    End Property
End Class

''' <summary>
''' Finds, installs and loads add-ons from the "addons" folder next to the app (one sub-folder per add-on id).
''' Each add-on gets its own load context; the SDK assembly is shared with the app so types match.
''' Removing or replacing a loaded add-on is finished at the next start (its DLLs are in use).
''' </summary>
Public Class AddonManager

    Public ReadOnly Property Root As String = Path.Combine(AppContext.BaseDirectory, "addons")
    Private ReadOnly _statePath As String = Path.Combine(Path.GetDirectoryName(ProfileStore.DefaultPath()), "addons.json")
    Private ReadOnly _disabled As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
    Public ReadOnly Property Entries As New List(Of AddonEntry)

    Private Const NewSuffix As String = ".new"
    Private Const RemoveSuffix As String = ".remove"

    Public Sub New()
        Try
            If File.Exists(_statePath) Then
                Using doc = JsonDocument.Parse(File.ReadAllText(_statePath))
                    Dim arr As JsonElement
                    If doc.RootElement.TryGetProperty("disabled", arr) AndAlso arr.ValueKind = JsonValueKind.Array Then
                        For Each e In arr.EnumerateArray()
                            If e.ValueKind = JsonValueKind.String Then _disabled.Add(e.GetString())
                        Next
                    End If
                    Dim tok As JsonElement
                    If doc.RootElement.TryGetProperty("githubToken", tok) AndAlso tok.ValueKind = JsonValueKind.String Then _protectedToken = tok.GetString()
                End Using
            End If
        Catch
            ' a broken state file only means every add-on is enabled
        End Try
    End Sub

    Private Sub SaveState()
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath))
        File.WriteAllText(_statePath, JsonSerializer.Serialize(New With {
            .disabled = _disabled.OrderBy(Function(x) x).ToArray(),
            .githubToken = If(_protectedToken, "")}))
    End Sub

    Private _protectedToken As String

    ''' <summary>
    ''' GitHub token used to check and download add-on updates from private repositories
    ''' (fine-grained, Contents: Read-only). Stored encrypted for the current Windows user.
    ''' </summary>
    Public Property GitHubToken As String
        Get
            Return Secret.Unprotect(If(_protectedToken, ""))
        End Get
        Set(value As String)
            _protectedToken = If(String.IsNullOrWhiteSpace(value), "", Secret.Protect(value.Trim()))
            SaveState()
        End Set
    End Property

    Public ReadOnly Property HasGitHubToken As Boolean
        Get
            Return Not String.IsNullOrEmpty(_protectedToken)
        End Get
    End Property

    ''' <summary>Finishes removals and updates that waited for a restart. Call before LoadAll.</summary>
    Public Sub ApplyPending()
        If Not Directory.Exists(Root) Then Return
        For Each marker In Directory.GetFiles(Root, "*" & RemoveSuffix)
            Dim folderPath = marker.Substring(0, marker.Length - RemoveSuffix.Length)
            Try
                If Directory.Exists(folderPath) Then Directory.Delete(folderPath, True)
                File.Delete(marker)
            Catch
            End Try
        Next
        For Each staged In Directory.GetDirectories(Root, "*" & NewSuffix)
            Dim folderPath = staged.Substring(0, staged.Length - NewSuffix.Length)
            Try
                If Directory.Exists(folderPath) Then Directory.Delete(folderPath, True)
                Directory.Move(staged, folderPath)
            Catch
            End Try
        Next
    End Sub

    ''' <summary>Reads every add-on folder and starts the enabled ones.</summary>
    Public Sub LoadAll(env As IAddonEnvironment)
        Entries.Clear()
        If Not Directory.Exists(Root) Then Return
        For Each folderPath In Directory.GetDirectories(Root).OrderBy(Function(d) d, StringComparer.OrdinalIgnoreCase)
            If folderPath.EndsWith(NewSuffix, StringComparison.OrdinalIgnoreCase) Then Continue For
            Dim e As New AddonEntry With {.Folder = folderPath}
            Entries.Add(e)
            Try
                e.Manifest = AddonManifests.Parse(File.ReadAllText(Path.Combine(folderPath, AddonManifests.FileName)))
            Catch ex As Exception
                e.Problem = If(TypeOf ex Is FileNotFoundException, "Λείπει το addon.json.", ex.Message)
                Continue For
            End Try
            e.Enabled = Not _disabled.Contains(e.Manifest.Id)
            e.PendingRemove = File.Exists(folderPath & RemoveSuffix)
            e.PendingUpdate = Directory.Exists(folderPath & NewSuffix)
            If Not e.Enabled OrElse e.PendingRemove Then Continue For
            e.Problem = AddonManifests.Incompatibility(e.Manifest, Updater.CurrentVersion, AddonSdk.Version)
            If e.Problem IsNot Nothing Then Continue For
            Load(e, env)
        Next
    End Sub

    ''' <summary>After an install: lists new folders and staged updates without loading anything.</summary>
    Public Sub ReloadListOnly()
        If Not Directory.Exists(Root) Then Return
        For Each folderPath In Directory.GetDirectories(Root)
            If folderPath.EndsWith(NewSuffix, StringComparison.OrdinalIgnoreCase) Then
                Dim baseDir = folderPath.Substring(0, folderPath.Length - NewSuffix.Length)
                Dim known = Entries.FirstOrDefault(Function(x) String.Equals(x.Folder, baseDir, StringComparison.OrdinalIgnoreCase))
                If known IsNot Nothing Then known.PendingUpdate = True
                Continue For
            End If
            Dim existing = Entries.FirstOrDefault(Function(x) String.Equals(x.Folder, folderPath, StringComparison.OrdinalIgnoreCase))
            If existing IsNot Nothing AndAlso existing.Loaded Then Continue For
            If existing IsNot Nothing Then Entries.Remove(existing)
            Dim e As New AddonEntry With {.Folder = folderPath}
            Try
                e.Manifest = AddonManifests.Parse(File.ReadAllText(Path.Combine(folderPath, AddonManifests.FileName)))
                e.Enabled = Not _disabled.Contains(e.Manifest.Id)
            Catch ex As Exception
                e.Problem = ex.Message
            End Try
            Entries.Add(e)
        Next
    End Sub

    Private Sub Load(e As AddonEntry, env As IAddonEnvironment)
        Try
            Dim dll = Path.Combine(e.Folder, e.Manifest.Entry)
            If Not File.Exists(dll) Then Throw New FileNotFoundException("Δεν βρέθηκε το " & e.Manifest.Entry & ".")
            Dim alc As New AddonLoadContext(e.Manifest.Id, e.Folder)
            Dim asm = alc.LoadFromAssemblyPath(dll)
            Dim types = asm.GetExportedTypes().Where(Function(t) GetType(IAddon).IsAssignableFrom(t) AndAlso t.IsClass AndAlso Not t.IsAbstract).ToList()
            If types.Count = 0 Then Throw New InvalidOperationException("Το " & e.Manifest.Entry & " δεν έχει δημόσια κλάση που υλοποιεί το IAddon.")
            If types.Count > 1 Then Throw New InvalidOperationException("Το " & e.Manifest.Entry & " έχει πάνω από μία κλάση IAddon.")
            Dim instance = DirectCast(Activator.CreateInstance(types(0)), IAddon)
            Dim host As New AddonHost(e.Manifest, e.Folder, env)
            instance.Initialize(host)
            e.Pages = If(instance.CreatePages(), Enumerable.Empty(Of AddonPage)()).Where(Function(p) p IsNot Nothing AndAlso p.Content IsNot Nothing).ToList()
            e.Host = host
            e.Instance = instance
        Catch ex As Exception
            Dim inner = If(TypeOf ex Is TargetInvocationException AndAlso ex.InnerException IsNot Nothing, ex.InnerException, ex)
            e.Problem = "Σφάλμα φόρτωσης: " & inner.Message
            e.Instance = Nothing
            e.Pages.Clear()
        End Try
    End Sub

    Public Sub RaiseConnectionChanged()
        For Each e In Entries.Where(Function(x) x.Host IsNot Nothing)
            Try
                e.Host.RaiseConnectionChanged()
            Catch ex As Exception
                ' an add-on failing in its handler must not stop the others
            End Try
        Next
    End Sub

    Public Sub ShutdownAll()
        For Each e In Entries.Where(Function(x) x.Instance IsNot Nothing)
            Try
                e.Instance.Shutdown()
            Catch
            End Try
        Next
    End Sub

    ' ---------------- management (all changes take effect at the next start) ----------------

    Public Sub SetEnabled(e As AddonEntry, enabled As Boolean)
        If e.Manifest Is Nothing Then Return
        If enabled Then _disabled.Remove(e.Manifest.Id) Else _disabled.Add(e.Manifest.Id)
        e.Enabled = enabled
        SaveState()
    End Sub

    Public Sub Remove(e As AddonEntry)
        If e.Loaded Then
            File.WriteAllText(e.Folder & RemoveSuffix, "")
            e.PendingRemove = True
        Else
            Directory.Delete(e.Folder, True)
            Entries.Remove(e)
        End If
        If e.Manifest IsNot Nothing AndAlso _disabled.Remove(e.Manifest.Id) Then SaveState()
    End Sub

    ''' <summary>Reads the manifest of an add-on zip without installing it.</summary>
    Public Shared Function ReadZipManifest(zipPath As String) As AddonManifest
        Using zip = ZipFile.OpenRead(zipPath)
            Dim root = AddonManifests.FindRoot(zip.Entries.Select(Function(x) x.FullName))
            If root Is Nothing Then Throw New FormatException("Το αρχείο δεν είναι πρόσθετο: δεν έχει addon.json.")
            Dim entry = zip.Entries.First(Function(x) x.FullName.Replace("\"c, "/"c).Equals(root & AddonManifests.FileName, StringComparison.OrdinalIgnoreCase))
            Using r As New StreamReader(entry.Open())
                Return AddonManifests.Parse(r.ReadToEnd())
            End Using
        End Using
    End Function

    ''' <summary>
    ''' Unpacks an add-on zip into addons\&lt;id&gt;. If that add-on is running, it goes to addons\&lt;id&gt;.new
    ''' and replaces it at the next start. Returns the manifest.
    ''' </summary>
    Public Function Install(zipPath As String) As AddonManifest
        Dim m = ReadZipManifest(zipPath)
        Directory.CreateDirectory(Root)
        Dim target = Path.Combine(Root, m.Id)
        Dim running = Entries.Any(Function(x) x.Loaded AndAlso x.Manifest.Id = m.Id)
        Dim staging = target & NewSuffix
        If Directory.Exists(staging) Then Directory.Delete(staging, True)
        Directory.CreateDirectory(staging)
        Using zip = ZipFile.OpenRead(zipPath)
            Dim root = AddonManifests.FindRoot(zip.Entries.Select(Function(x) x.FullName))
            Dim full = Path.GetFullPath(staging) & Path.DirectorySeparatorChar
            For Each entry In zip.Entries
                Dim rel = AddonManifests.MapEntry(entry.FullName, root)
                If rel Is Nothing Then Continue For
                Dim dest = Path.GetFullPath(Path.Combine(staging, rel))
                If Not dest.StartsWith(full, StringComparison.OrdinalIgnoreCase) Then Continue For
                ' The app provides the SDK; an add-on's own copy would break type matching.
                If Path.GetFileName(dest).Equals("OracleServerDashboard.Addons.dll", StringComparison.OrdinalIgnoreCase) Then Continue For
                Directory.CreateDirectory(Path.GetDirectoryName(dest))
                entry.ExtractToFile(dest, True)
            Next
        End Using
        If Not File.Exists(Path.Combine(staging, m.Entry)) Then
            Directory.Delete(staging, True)
            Throw New FormatException("Το πρόσθετο δεν περιέχει το " & m.Entry & ".")
        End If
        If Not running Then
            If Directory.Exists(target) Then Directory.Delete(target, True)
            Directory.Move(staging, target)
            If File.Exists(target & RemoveSuffix) Then File.Delete(target & RemoveSuffix)
        End If
        If _disabled.Remove(m.Id) Then SaveState()
        Return m
    End Function

End Class

''' <summary>Load context of one add-on: its own DLLs from its folder, everything else (the SDK, .NET) shared with the app.</summary>
Friend Class AddonLoadContext
    Inherits AssemblyLoadContext

    Private ReadOnly _folder As String

    Public Sub New(id As String, folder As String)
        MyBase.New("addon:" & id, isCollectible:=False)
        _folder = folder
    End Sub

    Protected Overrides Function Load(name As AssemblyName) As Assembly
        If name.Name.Equals("OracleServerDashboard.Addons", StringComparison.OrdinalIgnoreCase) Then Return Nothing
        Dim candidate = Path.Combine(_folder, name.Name & ".dll")
        If File.Exists(candidate) Then Return LoadFromAssemblyPath(candidate)
        Return Nothing ' framework and shared assemblies come from the app
    End Function

    Protected Overrides Function LoadUnmanagedDll(unmanagedDllName As String) As IntPtr
        For Each candidate In {unmanagedDllName, unmanagedDllName & ".dll"}
            Dim p = Path.Combine(_folder, candidate)
            If File.Exists(p) Then Return LoadUnmanagedDllFromPath(p)
        Next
        Return IntPtr.Zero
    End Function

End Class

''' <summary>The app's side of <see cref="IAddonHost"/> for one add-on.</summary>
Public Class AddonHost
    Implements IAddonHost

    Private ReadOnly _manifest As AddonManifest
    Private ReadOnly _folder As String
    Private ReadOnly _env As IAddonEnvironment
    Private ReadOnly _settingsPath As String
    Private _settings As Dictionary(Of String, String)
    Private _secrets As Dictionary(Of String, String)

    Public Event ConnectionChanged As EventHandler Implements IAddonHost.ConnectionChanged

    Public Sub New(manifest As AddonManifest, folder As String, env As IAddonEnvironment)
        _manifest = manifest
        _folder = folder
        _env = env
        _settingsPath = Path.Combine(Path.GetDirectoryName(ProfileStore.DefaultPath()), "addon-settings", manifest.Id & ".json")
    End Sub

    Friend Sub RaiseConnectionChanged()
        RaiseEvent ConnectionChanged(Me, EventArgs.Empty)
    End Sub

    Public ReadOnly Property AppVersion As Version Implements IAddonHost.AppVersion
        Get
            Return Updater.CurrentVersion
        End Get
    End Property

    Public ReadOnly Property AddonId As String Implements IAddonHost.AddonId
        Get
            Return _manifest.Id
        End Get
    End Property

    Public ReadOnly Property AddonFolder As String Implements IAddonHost.AddonFolder
        Get
            Return _folder
        End Get
    End Property

    Public ReadOnly Property IsConnected As Boolean Implements IAddonHost.IsConnected
        Get
            Return _env.Session IsNot Nothing
        End Get
    End Property

    Public ReadOnly Property Server As ServerInfo Implements IAddonHost.Server
        Get
            Dim p = _env.Profile
            If p Is Nothing OrElse _env.Session Is Nothing Then Return Nothing
            Return New ServerInfo With {.Name = p.Name, .Host = p.Host.Trim(), .Port = p.Port, .User = p.User}
        End Get
    End Property

    Public ReadOnly Property ConnectionToken As CancellationToken Implements IAddonHost.ConnectionToken
        Get
            Return _env.ConnectionToken
        End Get
    End Property

    Private Function RequireSession() As SshSession
        Dim s = _env.Session
        If s Is Nothing Then Throw New InvalidOperationException("Δεν υπάρχει σύνδεση με server.")
        Return s
    End Function

    Private Function Link(ct As CancellationToken) As CancellationTokenSource
        Return CancellationTokenSource.CreateLinkedTokenSource(ct, _env.ConnectionToken)
    End Function

    ' ---------- commands ----------

    Public Async Function RunAsync(command As String, Optional timeoutSeconds As Integer = 60, Optional ct As CancellationToken = Nothing) As Task(Of AddonCommandResult) Implements IAddonHost.RunAsync
        Dim s = RequireSession()
        Using cts = Link(ct)
            Dim r = Await s.RunAsync(command, TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)), cts.Token)
            Return New AddonCommandResult With {.ExitCode = r.ExitCode, .Output = r.Output, .Error = r.Error}
        End Using
    End Function

    Public Async Function RunStreamingAsync(command As String, onOutput As Action(Of String), Optional ct As CancellationToken = Nothing) As Task(Of Integer) Implements IAddonHost.RunStreamingAsync
        Dim s = RequireSession()
        Using cts = Link(ct)
            Return Await s.RunStreamingAsync(command, Sub(chunk)
                                                          Try
                                                              onOutput?.Invoke(chunk)
                                                          Catch
                                                          End Try
                                                      End Sub, cts.Token)
        End Using
    End Function

    Public Function Quote(text As String) As String Implements IAddonHost.Quote
        Return Services.Quote(If(text, ""))
    End Function

    ' ---------- tunnels ----------

    Public Function OpenTunnelAsync(remotePort As Integer, Optional remoteHost As String = "127.0.0.1") As Task(Of Integer) Implements IAddonHost.OpenTunnelAsync
        Dim s = RequireSession()
        Return Task.Run(Function() s.StartTunnel(remotePort, remoteHost))
    End Function

    Public Async Function CreateHttpClientAsync(remotePort As Integer, Optional remoteHost As String = "127.0.0.1") As Task(Of HttpClient) Implements IAddonHost.CreateHttpClientAsync
        Dim local = Await OpenTunnelAsync(remotePort, remoteHost)
        Return New HttpClient() With {.BaseAddress = New Uri($"http://127.0.0.1:{local}/"), .Timeout = TimeSpan.FromSeconds(60)}
    End Function

    ' ---------- files ----------

    Private Function SftpAsync() As Task(Of Renci.SshNet.SftpClient)
        Dim s = RequireSession()
        Return Task.Run(Function() s.GetSftp())
    End Function

    Public Async Function ListFilesAsync(remoteDirectory As String, Optional ct As CancellationToken = Nothing) As Task(Of IReadOnlyList(Of AddonFileInfo)) Implements IAddonHost.ListFilesAsync
        Dim sftp = Await SftpAsync()
        Using cts = Link(ct)
            Return Await Task.Run(Function() CType(sftp.ListDirectory(remoteDirectory).
                Where(Function(f) f.Name <> "." AndAlso f.Name <> "..").
                Select(Function(f) New AddonFileInfo With {.Name = f.Name, .FullPath = f.FullName, .IsDirectory = f.IsDirectory, .Size = f.Length, .Modified = f.LastWriteTime}).
                ToList(), IReadOnlyList(Of AddonFileInfo)), cts.Token)
        End Using
    End Function

    Public Async Function ReadFileAsync(remotePath As String, Optional ct As CancellationToken = Nothing) As Task(Of Byte()) Implements IAddonHost.ReadFileAsync
        Dim sftp = Await SftpAsync()
        Using cts = Link(ct), ms As New MemoryStream()
            Await sftp.DownloadFileAsync(remotePath, ms, cts.Token)
            Return ms.ToArray()
        End Using
    End Function

    Public Async Function ReadTextAsync(remotePath As String, Optional ct As CancellationToken = Nothing) As Task(Of String) Implements IAddonHost.ReadTextAsync
        Return System.Text.Encoding.UTF8.GetString(Await ReadFileAsync(remotePath, ct))
    End Function

    Public Async Function WriteFileAsync(remotePath As String, data As Byte(), Optional ct As CancellationToken = Nothing) As Task Implements IAddonHost.WriteFileAsync
        Dim sftp = Await SftpAsync()
        Using cts = Link(ct), ms As New MemoryStream(If(data, Array.Empty(Of Byte)()))
            Await sftp.UploadFileAsync(ms, remotePath, cts.Token)
        End Using
    End Function

    Public Function WriteTextAsync(remotePath As String, text As String, Optional ct As CancellationToken = Nothing) As Task Implements IAddonHost.WriteTextAsync
        Return WriteFileAsync(remotePath, New System.Text.UTF8Encoding(False).GetBytes(If(text, "")), ct)
    End Function

    Public Async Function UploadFileAsync(localPath As String, remotePath As String, Optional progress As IProgress(Of Long) = Nothing, Optional ct As CancellationToken = Nothing) As Task Implements IAddonHost.UploadFileAsync
        Dim sftp = Await SftpAsync()
        Using cts = Link(ct), fs = File.OpenRead(localPath)
            Dim p = If(progress Is Nothing, Nothing, New Progress(Of Renci.SshNet.UploadFileProgressReport)(Sub(r) progress.Report(CLng(r.TotalBytesUploaded))))
            Await sftp.UploadFileAsync(fs, remotePath, True, p, cts.Token)
        End Using
    End Function

    Public Async Function DownloadFileAsync(remotePath As String, localPath As String, Optional progress As IProgress(Of Long) = Nothing, Optional ct As CancellationToken = Nothing) As Task Implements IAddonHost.DownloadFileAsync
        Dim sftp = Await SftpAsync()
        Dim tmp = localPath & ".part"
        Using cts = Link(ct)
            Try
                Using fs = File.Create(tmp)
                    Dim p = If(progress Is Nothing, Nothing, New Progress(Of Renci.SshNet.DownloadFileProgressReport)(Sub(r) progress.Report(CLng(r.TotalBytesDownloaded))))
                    Await sftp.DownloadFileAsync(remotePath, fs, p, cts.Token)
                End Using
                File.Move(tmp, localPath, True)
            Catch
                Try
                    File.Delete(tmp)
                Catch
                End Try
                Throw
            End Try
        End Using
    End Function

    ' ---------- settings ----------

    Private Sub EnsureSettings()
        If _settings IsNot Nothing Then Return
        _settings = New Dictionary(Of String, String)(StringComparer.Ordinal)
        _secrets = New Dictionary(Of String, String)(StringComparer.Ordinal)
        Try
            If Not File.Exists(_settingsPath) Then Return
            Using doc = JsonDocument.Parse(File.ReadAllText(_settingsPath))
                For Each pair In {("settings", _settings), ("secrets", _secrets)}
                    Dim obj As JsonElement
                    If doc.RootElement.TryGetProperty(pair.Item1, obj) AndAlso obj.ValueKind = JsonValueKind.Object Then
                        For Each prop In obj.EnumerateObject()
                            If prop.Value.ValueKind = JsonValueKind.String Then pair.Item2(prop.Name) = prop.Value.GetString()
                        Next
                    End If
                Next
            End Using
        Catch
        End Try
    End Sub

    Public Function GetSetting(key As String, Optional defaultValue As String = Nothing) As String Implements IAddonHost.GetSetting
        EnsureSettings()
        Dim v As String = Nothing
        Return If(_settings.TryGetValue(key, v), v, defaultValue)
    End Function

    Public Sub SetSetting(key As String, value As String) Implements IAddonHost.SetSetting
        EnsureSettings()
        If value Is Nothing Then _settings.Remove(key) Else _settings(key) = value
    End Sub

    Public Function GetSecret(key As String) As String Implements IAddonHost.GetSecret
        EnsureSettings()
        Dim v As String = Nothing
        Return If(_secrets.TryGetValue(key, v), Secret.Unprotect(v), Nothing)
    End Function

    Public Sub SetSecret(key As String, value As String) Implements IAddonHost.SetSecret
        EnsureSettings()
        If String.IsNullOrEmpty(value) Then _secrets.Remove(key) Else _secrets(key) = Secret.Protect(value)
    End Sub

    Public Sub SaveSettings() Implements IAddonHost.SaveSettings
        EnsureSettings()
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath))
        Dim tmp = _settingsPath & ".tmp"
        File.WriteAllText(tmp, JsonSerializer.Serialize(New With {.settings = _settings, .secrets = _secrets}, New JsonSerializerOptions With {.WriteIndented = True}))
        File.Move(tmp, _settingsPath, True)
    End Sub

    ' ---------- UI ----------

    Public Sub Notify(title As String, message As String, Optional isProblem As Boolean = False) Implements IAddonHost.Notify
        Dim ui = _env.UiControl
        If ui.IsDisposed Then Return
        If ui.InvokeRequired Then
            ui.BeginInvoke(Sub() _env.NotifyFromAddon(_manifest.Name, title, message, isProblem))
        Else
            _env.NotifyFromAddon(_manifest.Name, title, message, isProblem)
        End If
    End Sub

    Public Sub ShowPage(page As AddonPage) Implements IAddonHost.ShowPage
        Dim ui = _env.UiControl
        If ui.InvokeRequired Then
            ui.BeginInvoke(Sub() _env.ShowAddonPage(page))
        Else
            _env.ShowAddonPage(page)
        End If
    End Sub

End Class
