Option Strict On
Option Explicit On

Imports System.Text.Json
Imports System.Text.RegularExpressions

Namespace Core

    ''' <summary>
    ''' addon.json "update": the GitHub repository whose releases carry the add-on zip.
    ''' One repository can hold several add-ons: each uses its own tag prefix (e.g. "ws-agora-" → tag ws-agora-1.0.2).
    ''' </summary>
    Public Class AddonUpdateSource
        ''' <summary>owner/name, e.g. polemarxos/Oracle-Server-Dashboard-Addons. May be private (needs a token).</summary>
        Public Property Repo As String = ""
        ''' <summary>Zip file name in the release, e.g. WsAgora.zip.</summary>
        Public Property Asset As String = ""
        ''' <summary>Tag = prefix + version. Empty prefix: tags like 1.0.2 or v1.0.2.</summary>
        Public Property TagPrefix As String = ""
    End Class

    ''' <summary>A newer release of an add-on, with what is needed to download and check it.</summary>
    Public Class AddonRelease
        Public Property Version As Version
        Public Property Tag As String = ""
        Public Property Notes As String = ""
        ''' <summary>Public download URL (works without a token only for public repos).</summary>
        Public Property DownloadUrl As String = ""
        ''' <summary>API URL of the asset (with a token and Accept: application/octet-stream; works for private repos).</summary>
        Public Property ApiUrl As String = ""
        ''' <summary>SHA-256 GitHub reports for the asset (lower-case hex), or "".</summary>
        Public Property Digest As String = ""
        Public Property SumsDownloadUrl As String = ""
        Public Property SumsApiUrl As String = ""
        Public Property Size As Long
    End Class

    Public Module AddonUpdates

        Private ReadOnly RepoPattern As New Regex("^[A-Za-z0-9-]{1,39}/[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant)
        Private ReadOnly AssetPattern As New Regex("^[A-Za-z0-9][A-Za-z0-9._-]{0,100}\.zip$", RegexOptions.CultureInvariant)
        Private ReadOnly PrefixPattern As New Regex("^[A-Za-z0-9._-]{0,40}$", RegexOptions.CultureInvariant)

        ''' <summary>What is wrong with an update source, or Nothing.</summary>
        Public Function Validate(u As AddonUpdateSource) As String
            If Not RepoPattern.IsMatch(If(u.Repo, "")) Then Return "το repo πρέπει να είναι της μορφής owner/name."
            If Not AssetPattern.IsMatch(If(u.Asset, "")) Then Return "το asset πρέπει να είναι όνομα αρχείου .zip."
            If Not PrefixPattern.IsMatch(If(u.TagPrefix, "")) Then Return "μη έγκυρο tagPrefix."
            Return Nothing
        End Function

        ''' <summary>GitHub API URL listing the repository's releases (newest first).</summary>
        Public Function ReleasesApi(u As AddonUpdateSource) As String
            Return $"https://api.github.com/repos/{u.Repo}/releases?per_page=50"
        End Function

        ''' <summary>"ws-agora-1.0.2" with prefix "ws-agora-" → 1.0.2; Nothing if the tag belongs to something else.</summary>
        Public Function TagVersion(tag As String, prefix As String) As Version
            Dim t = If(tag, "")
            Dim p = If(prefix, "")
            If Not t.StartsWith(p, StringComparison.OrdinalIgnoreCase) Then Return Nothing
            Dim rest = t.Substring(p.Length)
            If rest.StartsWith("v", StringComparison.OrdinalIgnoreCase) Then rest = rest.Substring(1)
            Dim v As Version = Nothing
            If Not Version.TryParse(rest, v) Then Return Nothing
            Return New Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build))
        End Function

        ''' <summary>
        ''' From GitHub's release list, the newest published release of this add-on that is newer than
        ''' <paramref name="installed"/> and has the zip plus a checksum (SHA256SUMS.txt or GitHub's digest).
        ''' Download URLs must belong to the same repository.
        ''' </summary>
        Public Function FindUpdate(releasesJson As String, u As AddonUpdateSource, installed As Version) As AddonRelease
            Dim best As AddonRelease = Nothing
            Dim inst = New Version(installed.Major, Math.Max(0, installed.Minor), Math.Max(0, installed.Build))
            Dim dlPrefix = $"https://github.com/{u.Repo}/releases/download/"
            Dim apiPrefix = $"https://api.github.com/repos/{u.Repo}/releases/assets/"
            Using doc = JsonDocument.Parse(releasesJson)
                If doc.RootElement.ValueKind <> JsonValueKind.Array Then Return Nothing
                For Each rel In doc.RootElement.EnumerateArray()
                    If Bool(rel, "draft") OrElse Bool(rel, "prerelease") Then Continue For
                    Dim tag = Str(rel, "tag_name")
                    Dim v = TagVersion(tag, u.TagPrefix)
                    If v Is Nothing OrElse v <= inst Then Continue For
                    If best IsNot Nothing AndAlso v <= best.Version Then Continue For
                    Dim r As New AddonRelease With {.Version = v, .Tag = tag, .Notes = Str(rel, "body")}
                    Dim assets As JsonElement
                    If Not rel.TryGetProperty("assets", assets) OrElse assets.ValueKind <> JsonValueKind.Array Then Continue For
                    For Each a In assets.EnumerateArray()
                        Dim name = Str(a, "name")
                        Dim dl = Str(a, "browser_download_url")
                        Dim api = Str(a, "url")
                        If Not dl.StartsWith(dlPrefix, StringComparison.OrdinalIgnoreCase) OrElse Not api.StartsWith(apiPrefix, StringComparison.OrdinalIgnoreCase) Then Continue For
                        If name.Equals(u.Asset, StringComparison.OrdinalIgnoreCase) Then
                            r.DownloadUrl = dl : r.ApiUrl = api
                            Dim d = Str(a, "digest")
                            If d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) Then r.Digest = d.Substring(7).ToLowerInvariant()
                            Dim sz As JsonElement
                            If a.TryGetProperty("size", sz) AndAlso sz.ValueKind = JsonValueKind.Number Then r.Size = sz.GetInt64()
                        ElseIf name.Equals(UpdateInfo.SumsName, StringComparison.OrdinalIgnoreCase) Then
                            r.SumsDownloadUrl = dl : r.SumsApiUrl = api
                        End If
                    Next
                    If r.ApiUrl.Length = 0 Then Continue For
                    If r.Digest.Length <> 64 AndAlso r.SumsApiUrl.Length = 0 Then Continue For ' nothing to check it against
                    best = r
                Next
            End Using
            Return best
        End Function

        ''' <summary>
        ''' The SHA-256 the downloaded zip must have: from SHA256SUMS.txt when the release has one
        ''' (it must list the zip), otherwise GitHub's digest. If both exist they must agree.
        ''' </summary>
        Public Function ExpectedHash(r As AddonRelease, sumsText As String, assetName As String) As String
            Dim fromSums As String = Nothing
            If sumsText IsNot Nothing Then
                If Not UpdateInfo.ParseSums(sumsText).TryGetValue(assetName, fromSums) Then
                    Throw New InvalidOperationException("Το " & UpdateInfo.SumsName & " δεν έχει το " & assetName & ".")
                End If
            End If
            Dim digest = If(r.Digest.Length = 64, r.Digest, Nothing)
            If fromSums IsNot Nothing AndAlso digest IsNot Nothing AndAlso fromSums <> digest Then
                Throw New InvalidOperationException("Το SHA256SUMS.txt και το GitHub δίνουν διαφορετικό SHA-256 για το " & assetName & ".")
            End If
            Dim h = If(fromSums, digest)
            If h Is Nothing Then Throw New InvalidOperationException("Η έκδοση δεν έχει SHA-256 για έλεγχο.")
            Return h
        End Function

        Private Function Str(e As JsonElement, name As String) As String
            Dim v As JsonElement
            If e.TryGetProperty(name, v) AndAlso v.ValueKind = JsonValueKind.String Then Return If(v.GetString(), "")
            Return ""
        End Function

        Private Function Bool(e As JsonElement, name As String) As Boolean
            Dim v As JsonElement
            Return e.TryGetProperty(name, v) AndAlso v.ValueKind = JsonValueKind.True
        End Function

    End Module

End Namespace
