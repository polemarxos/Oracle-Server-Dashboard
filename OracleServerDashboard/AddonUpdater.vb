Option Strict On
Option Explicit On

Imports System.IO
Imports System.Net
Imports System.Net.Http
Imports System.Net.Http.Headers
Imports System.Security.Cryptography
Imports System.Threading
Imports OracleServerDashboard.Core

''' <summary>A newer version found for an installed add-on.</summary>
Public Class AddonUpdateFound
    Public Property Entry As AddonEntry
    Public Property Release As AddonRelease
End Class

Public Class AddonUpdateCheckResult
    Public Property Updates As New List(Of AddonUpdateFound)
    ''' <summary>repo → why it couldn't be checked (private without token, network…).</summary>
    Public Property Problems As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
End Class

''' <summary>
''' Updates add-ons that declare an "update" source in addon.json, from GitHub Releases.
''' Public repositories need nothing. Private ones need a GitHub token (fine-grained, read-only Contents),
''' sent only to api.github.com: the file itself is fetched through the asset API, and .NET drops the
''' token when GitHub redirects to its download host.
''' A zip is installed only if its SHA-256 matches the release (SHA256SUMS.txt or GitHub's digest)
''' and its addon.json has the same id and the expected version.
''' </summary>
Public Module AddonUpdater

    Private Function NewHttp(token As String, accept As String) As HttpClient
        Dim h As New HttpClient(New HttpClientHandler With {.AllowAutoRedirect = True}) With {.Timeout = TimeSpan.FromMinutes(10)}
        h.DefaultRequestHeaders.UserAgent.ParseAdd("OracleServerDashboard/" & Updater.CurrentVersion.ToString(3))
        h.DefaultRequestHeaders.Accept.ParseAdd(accept)
        h.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28")
        If Not String.IsNullOrEmpty(token) Then h.DefaultRequestHeaders.Authorization = New AuthenticationHeaderValue("Bearer", token)
        Return h
    End Function

    ''' <summary>Checks every installed add-on that has an update source. One request per repository.</summary>
    Public Async Function CheckAsync(manager As AddonManager, ct As CancellationToken) As Task(Of AddonUpdateCheckResult)
        Dim result As New AddonUpdateCheckResult
        Dim token = manager.GitHubToken
        Dim withSource = manager.Entries.Where(Function(e) e.Manifest IsNot Nothing AndAlso e.Manifest.Update IsNot Nothing AndAlso Not e.PendingRemove AndAlso Not e.PendingUpdate).ToList()
        If withSource.Count = 0 Then Return result
        Using http = NewHttp(token, "application/vnd.github+json")
            For Each repoGroup In withSource.GroupBy(Function(e) e.Manifest.Update.Repo, StringComparer.OrdinalIgnoreCase)
                Dim json As String
                Try
                    Using resp = Await http.GetAsync(AddonUpdates.ReleasesApi(repoGroup.First().Manifest.Update), ct)
                        If resp.StatusCode = HttpStatusCode.NotFound OrElse resp.StatusCode = HttpStatusCode.Unauthorized OrElse resp.StatusCode = HttpStatusCode.Forbidden Then
                            result.Problems(repoGroup.Key) = If(String.IsNullOrEmpty(token),
                                "ιδιωτικό repo (ή δεν υπάρχει): χρειάζεται κλειδί GitHub",
                                "το κλειδί GitHub δεν έχει πρόσβαση σε αυτό το repo")
                            Continue For
                        End If
                        resp.EnsureSuccessStatusCode()
                        json = Await resp.Content.ReadAsStringAsync(ct)
                    End Using
                Catch ex As Exception When Not TypeOf ex Is OperationCanceledException OrElse Not ct.IsCancellationRequested
                    result.Problems(repoGroup.Key) = ex.Message
                    Continue For
                End Try
                For Each e In repoGroup
                    Try
                        ' A staged update counts as installed: compare with the newest version on disk.
                        Dim installed = e.Manifest.Version
                        Dim rel = AddonUpdates.FindUpdate(json, e.Manifest.Update, installed)
                        If rel IsNot Nothing Then result.Updates.Add(New AddonUpdateFound With {.Entry = e, .Release = rel})
                    Catch ex As Exception
                        result.Problems(repoGroup.Key) = ex.Message
                    End Try
                Next
            Next
        End Using
        Return result
    End Function

    ''' <summary>
    ''' Downloads and checks the update, then installs it (staged until restart if the add-on is running).
    ''' </summary>
    Public Async Function InstallAsync(manager As AddonManager, found As AddonUpdateFound, progress As IProgress(Of (Done As Long, Total As Long)), ct As CancellationToken) As Task
        Dim token = manager.GitHubToken
        Dim src = found.Entry.Manifest.Update
        Dim rel = found.Release
        Dim usePrivateRoute = Not String.IsNullOrEmpty(token)

        ' 1. Expected hash
        Dim sumsText As String = Nothing
        If rel.SumsApiUrl.Length > 0 Then
            Using http = NewHttp(If(usePrivateRoute, token, Nothing), "application/octet-stream")
                sumsText = Await http.GetStringAsync(If(usePrivateRoute, rel.SumsApiUrl, rel.SumsDownloadUrl), ct)
            End Using
        End If
        Dim expected = AddonUpdates.ExpectedHash(rel, sumsText, src.Asset)

        ' 2. Zip to a temp file
        Dim tmp = Path.Combine(Path.GetTempPath(), $"osd-addon-{found.Entry.Manifest.Id}-{Guid.NewGuid():N}.zip")
        Try
            Using http = NewHttp(If(usePrivateRoute, token, Nothing), "application/octet-stream")
                Using resp = Await http.GetAsync(If(usePrivateRoute, rel.ApiUrl, rel.DownloadUrl), HttpCompletionOption.ResponseHeadersRead, ct)
                    resp.EnsureSuccessStatusCode()
                    Dim total = If(resp.Content.Headers.ContentLength, rel.Size)
                    Using s = Await resp.Content.ReadAsStreamAsync(ct), f = File.Create(tmp)
                        Dim buf(81919) As Byte
                        Dim done As Long
                        Do
                            Dim n = Await s.ReadAsync(buf, ct)
                            If n = 0 Then Exit Do
                            Await f.WriteAsync(buf.AsMemory(0, n), ct)
                            done += n
                            progress?.Report((done, total))
                        Loop
                    End Using
                End Using
            End Using

            ' 3. Checks: hash, same add-on, expected version, works with this app
            Dim actual As String
            Using f = File.OpenRead(tmp)
                actual = Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant()
            End Using
            If actual <> expected Then Throw New CryptographicException("Το αρχείο που κατέβηκε δεν ταιριάζει με το SHA-256 της έκδοσης. Δεν εγκαταστάθηκε.")
            Dim m = AddonManager.ReadZipManifest(tmp)
            If Not m.Id.Equals(found.Entry.Manifest.Id, StringComparison.Ordinal) Then Throw New InvalidOperationException($"Το zip είναι άλλο πρόσθετο ({m.Id}).")
            If New Version(m.Version.Major, Math.Max(0, m.Version.Minor), Math.Max(0, m.Version.Build)) <> rel.Version Then
                Throw New InvalidOperationException($"Το zip έχει έκδοση {m.Version.ToString(3)} αντί για {rel.Version.ToString(3)}.")
            End If
            Dim incompatible = AddonManifests.Incompatibility(m, Updater.CurrentVersion, AddonSdk.Version)
            If incompatible IsNot Nothing Then Throw New InvalidOperationException(incompatible & " Ενημερώστε πρώτα την εφαρμογή.")

            ' 4. Install (staged as <id>.new while the add-on is running)
            manager.Install(tmp)
        Finally
            Try
                If File.Exists(tmp) Then File.Delete(tmp)
            Catch
            End Try
        End Try
    End Function

End Module
