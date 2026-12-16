Option Strict On
Option Explicit On

Imports System.Security.Cryptography
Imports System.Text
Imports System.Text.Json

Namespace Core

    ''' <summary>A release on GitHub, as far as the updater needs it.</summary>
    Public Class ReleaseInfo
        Public Property Tag As String = ""
        Public Property Version As Version
        Public Property Notes As String = ""
        Public Property PageUrl As String = ""
        ''' <summary>Asset file name → download URL.</summary>
        Public Property Assets As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
    End Class

    ''' <summary>
    ''' Pure logic of the self-update: which release, which file, and whether the downloaded bytes can be trusted.
    ''' The UI side (download, swap the exe, restart) is in Updater.vb.
    ''' </summary>
    Public Module UpdateInfo

        Public Const Repo As String = "polemarxos/Oracle-Server-Dashboard"
        Public Const LatestApi As String = "https://api.github.com/repos/" & Repo & "/releases/latest"
        Public Const DownloadPrefix As String = "https://github.com/" & Repo & "/releases/download/"
        Public Const SumsName As String = "SHA256SUMS.txt"
        Public Const SigName As String = "SHA256SUMS.txt.sig"

        Public Const EditionFramework As String = "fd"
        Public Const EditionStandalone As String = "standalone"

        ''' <summary>The exe in the release for this edition.</summary>
        Public Function AssetNameFor(edition As String) As String
            Return If(edition = EditionStandalone, "OracleServerDashboard-standalone.exe", "OracleServerDashboard.exe")
        End Function

        ''' <summary>"1.2.3" or "v1.2.3" → Version; Nothing if it isn't a plain version.</summary>
        Public Function ParseTag(tag As String) As Version
            Dim t = If(tag, "").Trim()
            If t.StartsWith("v", StringComparison.OrdinalIgnoreCase) Then t = t.Substring(1)
            Dim v As Version = Nothing
            If Not Version.TryParse(t, v) Then Return Nothing
            Return v
        End Function

        ''' <summary>True only for a strictly newer version (compares numbers, so 1.10.0 &gt; 1.9.0).</summary>
        Public Function IsNewer(current As Version, tag As String) As Boolean
            Dim v = ParseTag(tag)
            If v Is Nothing OrElse current Is Nothing Then Return False
            Return Normalize(v) > Normalize(current)
        End Function

        Private Function Normalize(v As Version) As Version
            Return New Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build))
        End Function

        ''' <summary>Reads GitHub's release JSON. Only download URLs of this repository are kept.</summary>
        Public Function ParseRelease(json As String) As ReleaseInfo
            Using doc = JsonDocument.Parse(json)
                Dim root = doc.RootElement
                Dim r As New ReleaseInfo
                Dim el As JsonElement
                If root.TryGetProperty("tag_name", el) AndAlso el.ValueKind = JsonValueKind.String Then r.Tag = el.GetString()
                r.Version = ParseTag(r.Tag)
                If root.TryGetProperty("body", el) AndAlso el.ValueKind = JsonValueKind.String Then r.Notes = If(el.GetString(), "")
                If root.TryGetProperty("html_url", el) AndAlso el.ValueKind = JsonValueKind.String Then r.PageUrl = If(el.GetString(), "")
                If root.TryGetProperty("draft", el) AndAlso el.ValueKind = JsonValueKind.True Then Return Nothing
                If root.TryGetProperty("prerelease", el) AndAlso el.ValueKind = JsonValueKind.True Then Return Nothing
                If root.TryGetProperty("assets", el) AndAlso el.ValueKind = JsonValueKind.Array Then
                    For Each a In el.EnumerateArray()
                        Dim n As JsonElement, u As JsonElement
                        If Not a.TryGetProperty("name", n) OrElse Not a.TryGetProperty("browser_download_url", u) Then Continue For
                        Dim url = u.GetString()
                        If url Is Nothing OrElse Not url.StartsWith(DownloadPrefix, StringComparison.Ordinal) Then Continue For
                        r.Assets(n.GetString()) = url
                    Next
                End If
                If r.Version Is Nothing Then Return Nothing
                Return r
            End Using
        End Function

        ''' <summary>SHA256SUMS.txt lines "hash  name" (sha256sum / our workflow format) → name → lower-case hash.</summary>
        Public Function ParseSums(text As String) As Dictionary(Of String, String)
            Dim d As New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
            For Each raw In (If(text, "")).Replace(vbCr, "").Split(ControlChars.Lf)
                Dim line = raw.Trim()
                If line.Length < 66 Then Continue For
                Dim hash = line.Substring(0, 64)
                If Not hash.All(Function(c) Uri.IsHexDigit(c)) Then Continue For
                Dim name = line.Substring(64).Trim().TrimStart("*"c)
                If name.Length > 0 Then d(name) = hash.ToLowerInvariant()
            Next
            Return d
        End Function

        ''' <summary>
        ''' Checks an ECDSA P-256 / SHA-256 signature (DER, as made by openssl dgst -sign) of SHA256SUMS.txt
        ''' with the public key built into the app.
        ''' </summary>
        Public Function VerifySignature(data As Byte(), signature As Byte(), publicKeyPem As String) As Boolean
            If data Is Nothing OrElse signature Is Nothing OrElse String.IsNullOrWhiteSpace(publicKeyPem) Then Return False
            Try
                Using key = ECDsa.Create()
                    key.ImportFromPem(publicKeyPem)
                    Return key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)
                End Using
            Catch ex As Exception When TypeOf ex Is CryptographicException OrElse TypeOf ex Is ArgumentException
                Return False
            End Try
        End Function

        Public Function Sha256Hex(data As Byte()) As String
            Return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant()
        End Function

        ''' <summary>Release notes without the download hint the workflow appends.</summary>
        Public Function CleanNotes(notes As String) As String
            Dim t = If(notes, "").Replace(vbCr, "")
            Dim i = t.IndexOf("**Λήψη:**", StringComparison.Ordinal)
            If i >= 0 Then t = t.Substring(0, i)
            Return t.Trim()
        End Function

    End Module

End Namespace
