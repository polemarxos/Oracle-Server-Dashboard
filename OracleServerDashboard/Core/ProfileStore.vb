Option Strict On
Option Explicit On

Imports System.IO
Imports System.Text.Json

Namespace Core

    ''' <summary>
    ''' Saves server profiles as JSON. The file is written only when the user saves a profile,
    ''' never during monitoring (metrics history stays in memory).
    ''' </summary>
    Public Class ProfileStore

        Private Shared ReadOnly Options As New JsonSerializerOptions With {.WriteIndented = True}

        Public ReadOnly Property FilePath As String

        Public Sub New(filePath As String)
            Me.FilePath = filePath
        End Sub

        Public Shared Function DefaultPath() As String
            Return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                "OracleServerDashboard", "profiles.json")
        End Function

        Public Function Load() As List(Of ServerProfile)
            Try
                If Not File.Exists(FilePath) Then Return New List(Of ServerProfile)
                Dim list = JsonSerializer.Deserialize(Of List(Of ServerProfile))(File.ReadAllText(FilePath), Options)
                Return If(list, New List(Of ServerProfile))
            Catch ex As JsonException
                ' Keep the broken file for the user and start empty instead of crashing.
                Try
                    File.Copy(FilePath, FilePath & ".broken", True)
                Catch
                End Try
                Return New List(Of ServerProfile)
            End Try
        End Function

        Public Sub Save(profiles As IEnumerable(Of ServerProfile))
            Dim dir = Path.GetDirectoryName(FilePath)
            If Not String.IsNullOrEmpty(dir) Then Directory.CreateDirectory(dir)
            Dim tmp = FilePath & ".tmp"
            File.WriteAllText(tmp, JsonSerializer.Serialize(profiles.ToList(), Options))
            File.Move(tmp, FilePath, True)
        End Sub

    End Class

End Namespace
