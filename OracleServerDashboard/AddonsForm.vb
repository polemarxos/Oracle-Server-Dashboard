Option Strict On
Option Explicit On

Imports System.IO
Imports System.Security.Cryptography

''' <summary>Install, enable/disable and remove add-ons. Changes apply after a restart.</summary>
Public Class AddonsForm
    Inherits DialogBase

    Private ReadOnly _manager As AddonManager
    Private ReadOnly lv As New ListView() With {.Width = 640, .Height = 230, .MultiSelect = False, .Margin = New Padding(0, 0, 0, 8)}
    Private ReadOnly lblInfo As Label
    Private ReadOnly btnInstall As Button = MakeButton("Εγκατάσταση από αρχείο…", ButtonKind.Primary, IcoAdd)
    Private ReadOnly btnToggle As Button = MakeButton("Απενεργοποίηση", ButtonKind.Secondary)
    Private ReadOnly btnRemove As Button = MakeButton("Αφαίρεση", ButtonKind.Danger, IcoDelete)
    Private ReadOnly btnFolder As Button = MakeButton("Φάκελος", ButtonKind.Ghost, IcoFolder)

    ''' <summary>True when something changed that needs a restart.</summary>
    Public Property RestartNeeded As Boolean

    Public Sub New(manager As AddonManager)
        MyBase.New("Πρόσθετα", "Κλείσιμο")
        _manager = manager
        Dim head = AddLabel("Πρόσθετα")
        head.Font = Theme.UiFontBold
        AddLabel("Τα πρόσθετα προσθέτουν σελίδες στην εφαρμογή. Τρέχουν με τα ίδια δικαιώματα με την εφαρμογή και " &
                 "έχουν πρόσβαση στον server σας, οπότε εγκαταστήστε μόνο πρόσθετα που εμπιστεύεστε.", True, 640)

        Theme.StyleList(lv)
        lv.BorderStyle = BorderStyle.FixedSingle
        lv.Columns.Add("Πρόσθετο", 190)
        lv.Columns.Add("Έκδοση", 70)
        lv.Columns.Add("Δημιουργός", 110)
        lv.Columns.Add("Κατάσταση", 250)
        Content.Controls.Add(lv)
        lblInfo = AddLabel("", True, 640)

        Dim row As New FlowLayoutPanel() With {.AutoSize = True, .WrapContents = False, .BackColor = Theme.Surface, .Margin = Padding.Empty}
        row.Controls.AddRange({btnInstall, btnToggle, btnRemove, btnFolder})
        Content.Controls.Add(row)
        CancelBtn.Visible = False
        AddButtons()

        AddHandler lv.SelectedIndexChanged, Sub() UpdateButtons()
        AddHandler btnInstall.Click, Sub() InstallFromFile()
        AddHandler btnToggle.Click, Sub() Toggle()
        AddHandler btnRemove.Click, Sub() RemoveSelected()
        AddHandler btnFolder.Click, Sub()
                                        Directory.CreateDirectory(_manager.Root)
                                        Process.Start(New ProcessStartInfo("explorer.exe", _manager.Root) With {.UseShellExecute = True})?.Dispose()
                                    End Sub
        Fill()
    End Sub

    Private Function Selected() As AddonEntry
        If lv.SelectedItems.Count <> 1 Then Return Nothing
        Return DirectCast(lv.SelectedItems(0).Tag, AddonEntry)
    End Function

    Private Sub Fill()
        lv.Items.Clear()
        For Each e In _manager.Entries
            Dim status As String
            If e.PendingRemove Then
                status = "Θα αφαιρεθεί στην επανεκκίνηση"
            ElseIf e.PendingUpdate Then
                status = "Νέα έκδοση στην επανεκκίνηση"
            ElseIf e.Problem IsNot Nothing Then
                status = e.Problem
            ElseIf Not e.Enabled Then
                status = If(e.Loaded, "Απενεργοποιείται στην επανεκκίνηση", "Ανενεργό")
            ElseIf e.Loaded Then
                status = "Ενεργό" & If(e.Pages.Count > 0, $" · {e.Pages.Count} σελίδ" & If(e.Pages.Count = 1, "α", "ες"), "")
            Else
                status = "Ενεργοποιείται στην επανεκκίνηση"
            End If
            Dim it As New ListViewItem({e.DisplayName, If(e.Manifest?.Version?.ToString(3), "—"), If(e.Manifest?.Author, ""), status}) With {.Tag = e}
            If e.Problem IsNot Nothing Then it.ForeColor = Theme.Danger
            If Not e.Enabled OrElse e.PendingRemove Then it.ForeColor = Theme.Muted
            lv.Items.Add(it)
        Next
        If lv.Items.Count = 0 Then lblInfo.Text = "Δεν υπάρχουν πρόσθετα. Ένα πρόσθετο είναι αρχείο .zip με addon.json μέσα."
        UpdateButtons()
    End Sub

    Private Sub UpdateButtons()
        Dim e = Selected()
        btnToggle.Enabled = e IsNot Nothing AndAlso e.Manifest IsNot Nothing AndAlso Not e.PendingRemove
        btnRemove.Enabled = e IsNot Nothing AndAlso Not e.PendingRemove
        btnToggle.Text = If(e IsNot Nothing AndAlso Not e.Enabled, "Ενεργοποίηση", "Απενεργοποίηση")
        If e IsNot Nothing Then lblInfo.Text = If(e.Manifest?.Description, "")
    End Sub

    Private Sub InstallFromFile()
        Using d As New OpenFileDialog() With {.Title = "Εγκατάσταση πρόσθετου", .Filter = "Πρόσθετο (*.zip)|*.zip"}
            If d.ShowDialog(Me) <> DialogResult.OK Then Return
            Dim m As Core.AddonManifest
            Try
                m = AddonManager.ReadZipManifest(d.FileName)
            Catch ex As Exception
                Warn("Δεν είναι έγκυρο πρόσθετο: " & ex.Message, Nothing)
                Return
            End Try
            Dim incompatible = Core.AddonManifests.Incompatibility(m, Updater.CurrentVersion, AddonSdk.Version)
            If incompatible IsNot Nothing Then
                Warn(incompatible, Nothing)
                Return
            End If
            Dim hash As String
            Using fs = File.OpenRead(d.FileName)
                hash = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant()
            End Using
            Dim existing = _manager.Entries.FirstOrDefault(Function(x) x.Manifest IsNot Nothing AndAlso x.Manifest.Id = m.Id)
            Dim msg = $"{m.Name} {m.Version.ToString(3)}" & If(m.Author.Length > 0, $" από {m.Author}", "") & Environment.NewLine &
                      If(m.Description.Length > 0, m.Description & Environment.NewLine, "") & Environment.NewLine &
                      If(existing IsNot Nothing, $"Θα αντικαταστήσει την έκδοση {existing.Manifest.Version.ToString(3)} που υπάρχει." & Environment.NewLine & Environment.NewLine, "") &
                      "Το πρόσθετο θα τρέχει με τα δικαιώματα της εφαρμογής και θα έχει πρόσβαση στον server σας." & Environment.NewLine &
                      "SHA-256: " & hash & Environment.NewLine & Environment.NewLine & "Εγκατάσταση;"
            If MessageBox.Show(Me, msg, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) <> DialogResult.Yes Then Return
            Try
                _manager.Install(d.FileName)
            Catch ex As UnauthorizedAccessException
                Warn("Δεν επιτρέπεται εγγραφή στον φάκελο της εφαρμογής. Μετακινήστε την εφαρμογή σε φάκελο σας (π.χ. Έγγραφα).", Nothing)
                Return
            Catch ex As Exception
                Warn("Η εγκατάσταση απέτυχε: " & ex.Message, Nothing)
                Return
            End Try
            RestartNeeded = True
            _manager.ReloadListOnly()
            Fill()
        End Using
    End Sub

    Private Sub Toggle()
        Dim e = Selected()
        If e Is Nothing Then Return
        _manager.SetEnabled(e, Not e.Enabled)
        RestartNeeded = True
        Fill()
    End Sub

    Private Sub RemoveSelected()
        Dim e = Selected()
        If e Is Nothing Then Return
        If MessageBox.Show(Me, $"Αφαίρεση του «{e.DisplayName}»;" & Environment.NewLine & "Οι ρυθμίσεις του μένουν, αν το ξαναεγκαταστήσετε.",
                           Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) <> DialogResult.Yes Then Return
        Try
            _manager.Remove(e)
        Catch ex As Exception
            Warn("Δεν αφαιρέθηκε: " & ex.Message, Nothing)
            Return
        End Try
        If e.Loaded Then RestartNeeded = True
        Fill()
    End Sub

End Class
