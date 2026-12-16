Option Strict On
Option Explicit On

Imports System.Runtime.InteropServices
Imports System.Text.Json

Namespace Core

    ''' <summary>
    ''' External tools the app may download. Everything goes in the "tools" folder next to the app,
    ''' one subfolder per tool (e.g. tools\OpenSSH).
    ''' </summary>
    Public Module ToolsCatalog

        Public Const ToolsFolderName As String = "tools"
        Public Const OpenSshFolder As String = "OpenSSH"
        Public Const OpenSshReleaseApi As String = "https://api.github.com/repos/PowerShell/Win32-OpenSSH/releases/latest"

        Public Function ToolsDir(appDir As String) As String
            Return IO.Path.Combine(appDir, ToolsFolderName)
        End Function

        Public Function OpenSshDir(appDir As String) As String
            Return IO.Path.Combine(ToolsDir(appDir), OpenSshFolder)
        End Function

        ''' <summary>Zip name of the Win32-OpenSSH build for this processor.</summary>
        Public Function OpenSshAssetName(arch As Architecture) As String
            Select Case arch
                Case Architecture.Arm64 : Return "OpenSSH-ARM64.zip"
                Case Architecture.X86 : Return "OpenSSH-Win32.zip"
                Case Else : Return "OpenSSH-Win64.zip"
            End Select
        End Function

        Public Class ReleaseAsset
            Public Property Tag As String = ""
            Public Property Url As String = ""
            Public Property Size As Long
            ''' <summary>Lower-case hex SHA-256 published by GitHub for the file.</summary>
            Public Property Sha256 As String = ""
        End Class

        ''' <summary>
        ''' Reads GitHub's release JSON and returns the asset with its SHA-256.
        ''' Returns Nothing if the asset is missing or GitHub gives no checksum (then nothing is downloaded).
        ''' </summary>
        Public Function FindAsset(releaseJson As String, assetName As String) As ReleaseAsset
            Using doc = JsonDocument.Parse(releaseJson)
                Dim root = doc.RootElement
                Dim tagEl As JsonElement
                Dim tag = If(root.TryGetProperty("tag_name", tagEl) AndAlso tagEl.ValueKind = JsonValueKind.String, tagEl.GetString(), "")
                Dim assets As JsonElement
                If Not root.TryGetProperty("assets", assets) OrElse assets.ValueKind <> JsonValueKind.Array Then Return Nothing
                For Each a In assets.EnumerateArray()
                    Dim name As JsonElement, url As JsonElement, digest As JsonElement, size As JsonElement
                    If Not a.TryGetProperty("name", name) OrElse name.GetString() <> assetName Then Continue For
                    If Not a.TryGetProperty("browser_download_url", url) Then Return Nothing
                    If Not a.TryGetProperty("digest", digest) OrElse digest.ValueKind <> JsonValueKind.String Then Return Nothing
                    Dim d = digest.GetString()
                    If d Is Nothing OrElse Not d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) Then Return Nothing
                    Dim hex = d.Substring(7).ToLowerInvariant()
                    If hex.Length <> 64 OrElse Not hex.All(Function(c) Uri.IsHexDigit(c)) Then Return Nothing
                    Dim u = url.GetString()
                    ' Only GitHub's own download host.
                    If u Is Nothing OrElse Not u.StartsWith("https://github.com/PowerShell/Win32-OpenSSH/releases/download/", StringComparison.Ordinal) Then Return Nothing
                    Return New ReleaseAsset With {
                        .Tag = If(tag, ""), .Url = u, .Sha256 = hex,
                        .Size = If(a.TryGetProperty("size", size) AndAlso size.ValueKind = JsonValueKind.Number, size.GetInt64(), 0)}
                Next
            End Using
            Return Nothing
        End Function

        ''' <summary>
        ''' The zip has one top folder (OpenSSH-Win64\ssh.exe ...). Returns the path inside the
        ''' tool folder for a zip entry, without that top folder, or Nothing to skip the entry.
        ''' Blocks entries that try to escape the folder (..\).
        ''' </summary>
        Public Function ExtractTarget(entryFullName As String) As String
            Dim parts = entryFullName.Replace("\"c, "/"c).Split("/"c, StringSplitOptions.RemoveEmptyEntries)
            If parts.Length < 2 Then Return Nothing
            Dim rest = parts.Skip(1).ToArray()
            If rest.Any(Function(p) p = ".." OrElse p = "." OrElse p.Contains(":"c)) Then Return Nothing
            Return String.Join(IO.Path.DirectorySeparatorChar, rest)
        End Function

    End Module

End Namespace
