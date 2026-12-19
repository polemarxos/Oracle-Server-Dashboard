Option Strict On
Option Explicit On

Imports System.Text.Json
Imports System.Text.RegularExpressions

Namespace Core

    ''' <summary>addon.json: what an add-on is and which DLL to load.</summary>
    Public Class AddonManifest
        Public Property Id As String = ""
        Public Property Name As String = ""
        Public Property Version As Version
        Public Property Author As String = ""
        Public Property Description As String = ""
        ''' <summary>DLL in the add-on folder that contains the IAddon class.</summary>
        Public Property Entry As String = ""
        ''' <summary>Add-on API version it was built for (AddonSdk.Version).</summary>
        Public Property Sdk As Integer
        Public Property MinAppVersion As Version
        ''' <summary>Where newer versions are published (optional "update" object). Nothing = no automatic updates.</summary>
        Public Property Update As AddonUpdateSource
    End Class

    Public Module AddonManifests

        Public Const FileName As String = "addon.json"
        Private ReadOnly IdPattern As New Regex("^[a-z0-9][a-z0-9-]{1,40}$", RegexOptions.CultureInvariant)
        Private ReadOnly EntryPattern As New Regex("^[A-Za-z0-9][A-Za-z0-9._-]{0,80}\.dll$", RegexOptions.CultureInvariant)

        ''' <summary>Reads addon.json. Throws FormatException with a Greek message if something is wrong.</summary>
        Public Function Parse(json As String) As AddonManifest
            Dim m As New AddonManifest
            Try
                Using doc = JsonDocument.Parse(json, New JsonDocumentOptions With {.AllowTrailingCommas = True, .CommentHandling = JsonCommentHandling.Skip})
                    Dim r = doc.RootElement
                    m.Id = Str(r, "id")
                    m.Name = Str(r, "name")
                    m.Author = Str(r, "author")
                    m.Description = Str(r, "description")
                    m.Entry = Str(r, "entry")
                    Dim v As Version = Nothing
                    If Version.TryParse(Str(r, "version"), v) Then m.Version = v
                    If Version.TryParse(Str(r, "minAppVersion"), v) Then m.MinAppVersion = v
                    Dim upd As JsonElement
                    If r.TryGetProperty("update", upd) AndAlso upd.ValueKind = JsonValueKind.Object Then
                        m.Update = New AddonUpdateSource With {.Repo = Str(upd, "repo"), .Asset = Str(upd, "asset"), .TagPrefix = Str(upd, "tagPrefix")}
                    End If
                    Dim sdk As JsonElement
                    If r.TryGetProperty("sdk", sdk) AndAlso sdk.ValueKind = JsonValueKind.Number Then m.Sdk = sdk.GetInt32()
                End Using
            Catch ex As JsonException
                Throw New FormatException("Το addon.json δεν είναι έγκυρο JSON: " & ex.Message)
            End Try
            If Not IdPattern.IsMatch(m.Id) Then Throw New FormatException("Μη έγκυρο id πρόσθετου (μόνο πεζά λατινικά, αριθμοί και -, π.χ. ws-command).")
            If m.Name.Trim().Length = 0 Then Throw New FormatException("Λείπει το όνομα (name) του πρόσθετου.")
            If m.Version Is Nothing Then Throw New FormatException("Λείπει ή δεν είναι έγκυρη η έκδοση (version), π.χ. 1.0.0.")
            If Not EntryPattern.IsMatch(m.Entry) Then Throw New FormatException("Το entry πρέπει να είναι όνομα αρχείου .dll μέσα στο πρόσθετο, π.χ. WsCommand.dll.")
            If m.Sdk < 1 Then Throw New FormatException("Λείπει η έκδοση API (sdk).")
            If m.Update IsNot Nothing Then
                Dim problem = AddonUpdates.Validate(m.Update)
                If problem IsNot Nothing Then Throw New FormatException("addon.json, update: " & problem)
            End If
            Return m
        End Function

        ''' <summary>Why this app can't run the add-on, or Nothing if it can.</summary>
        Public Function Incompatibility(m As AddonManifest, appVersion As Version, sdkVersion As Integer) As String
            If m.Sdk > sdkVersion Then Return $"Θέλει νεότερη έκδοση της εφαρμογής (API {m.Sdk}, η εφαρμογή έχει {sdkVersion})."
            If m.MinAppVersion IsNot Nothing AndAlso Norm(m.MinAppVersion) > Norm(appVersion) Then Return $"Θέλει Oracle Server Dashboard {m.MinAppVersion.ToString(3)} ή νεότερο."
            Return Nothing
        End Function

        Private Function Norm(v As Version) As Version
            Return New Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build))
        End Function

        ''' <summary>
        ''' An add-on zip has addon.json either at its root or inside one top folder.
        ''' Returns that folder prefix ("" or "Name/"), or Nothing if the zip has no addon.json.
        ''' </summary>
        Public Function FindRoot(entryNames As IEnumerable(Of String)) As String
            Dim names = entryNames.Select(Function(n) n.Replace("\"c, "/"c)).ToList()
            If names.Any(Function(n) n.Equals(FileName, StringComparison.OrdinalIgnoreCase)) Then Return ""
            Dim nested = names.Where(Function(n)
                                         Dim parts = n.Split("/"c)
                                         Return parts.Length = 2 AndAlso parts(1).Equals(FileName, StringComparison.OrdinalIgnoreCase)
                                     End Function).ToList()
            If nested.Count = 1 Then Return nested(0).Substring(0, nested(0).IndexOf("/"c) + 1)
            Return Nothing
        End Function

        ''' <summary>Relative path for a zip entry under the add-on root, or Nothing to skip it (outside the root, folders, unsafe names).</summary>
        Public Function MapEntry(entryName As String, root As String) As String
            Dim n = entryName.Replace("\"c, "/"c)
            If Not n.StartsWith(root, StringComparison.Ordinal) Then Return Nothing
            Dim rel = n.Substring(root.Length)
            If rel.Length = 0 OrElse rel.EndsWith("/"c) Then Return Nothing
            Dim parts = rel.Split("/"c)
            If parts.Any(Function(p) p.Length = 0 OrElse p = "." OrElse p = ".." OrElse p.Contains(":"c)) Then Return Nothing
            Return String.Join(IO.Path.DirectorySeparatorChar, parts)
        End Function

        Private Function Str(e As JsonElement, name As String) As String
            Dim v As JsonElement
            If e.TryGetProperty(name, v) AndAlso v.ValueKind = JsonValueKind.String Then Return If(v.GetString(), "").Trim()
            Return ""
        End Function

    End Module

End Namespace
