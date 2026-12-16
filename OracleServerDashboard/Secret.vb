Option Strict On
Option Explicit On

Imports System.Security.Cryptography
Imports System.Text

''' <summary>Encrypts passwords/passphrases with Windows DPAPI: only the same Windows user on the same PC can read them.</summary>
Public Module Secret

    Private ReadOnly Entropy As Byte() = Encoding.UTF8.GetBytes("OracleServerDashboard.v1")

    Public Function Protect(plain As String) As String
        If String.IsNullOrEmpty(plain) Then Return ""
        Dim data = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser)
        Return Convert.ToBase64String(data)
    End Function

    Public Function Unprotect(stored As String) As String
        If String.IsNullOrEmpty(stored) Then Return ""
        Try
            Dim data = ProtectedData.Unprotect(Convert.FromBase64String(stored), Entropy, DataProtectionScope.CurrentUser)
            Return Encoding.UTF8.GetString(data)
        Catch ex As Exception When TypeOf ex Is CryptographicException OrElse TypeOf ex Is FormatException
            ' Profile copied from another PC/user: the secret can't be read here.
            Return ""
        End Try
    End Function

End Module
