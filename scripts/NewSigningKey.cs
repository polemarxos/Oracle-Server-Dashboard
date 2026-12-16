// Makes a key pair for signing Oracle Server Dashboard releases.
// Run on your own PC:   dotnet run scripts/NewSigningKey.cs
// - private.pem: paste its whole content into GitHub → Settings → Secrets and variables → Actions → New secret,
//   name UPDATE_SIGNING_KEY. Then delete the file. Never commit it or share it.
// - public.pem: its content goes into UpdateSigningKey in OracleServerDashboard/Updater.vb.
using System.Security.Cryptography;

using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
File.WriteAllText("private.pem", key.ExportPkcs8PrivateKeyPem());
File.WriteAllText("public.pem", key.ExportSubjectPublicKeyInfoPem());
Console.WriteLine("Created private.pem (GitHub secret UPDATE_SIGNING_KEY, then delete it) and public.pem (for Updater.vb).");
