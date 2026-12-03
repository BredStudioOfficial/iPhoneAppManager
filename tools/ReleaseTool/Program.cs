using System.Security.Cryptography;
using System.Text.Json;
using App.Updates;

if(args.Length!=3||args[0]!="sign")throw new ArgumentException("Usage: ReleaseTool sign <zip> <output-directory>");
var archive=Path.GetFullPath(args[1]);var output=Path.GetFullPath(args[2]);Directory.CreateDirectory(output);
byte[] privateKey;
var supplied=Environment.GetEnvironmentVariable("UPDATE_SIGNING_KEY");
if(!string.IsNullOrEmpty(supplied))privateKey=Convert.FromBase64String(supplied);
else {var protectedFile=Environment.GetEnvironmentVariable("UPDATE_SIGNING_KEY_FILE")??Path.Combine(Directory.GetCurrentDirectory(),".tools","signing","update-key.dpapi");privateKey=ProtectedData.Unprotect(File.ReadAllBytes(protectedFile),null,DataProtectionScope.CurrentUser);}
try {
    using var key=ECDsa.Create();key.ImportPkcs8PrivateKey(privateKey,out _);
    using var pinned=ECDsa.Create();pinned.ImportFromPem(ReleaseTrust.PublicKey);
    if(!key.ExportSubjectPublicKeyInfo().SequenceEqual(pinned.ExportSubjectPublicKeyInfo()))throw new CryptographicException("Signing key does not match the client trust key.");
    await using var stream=File.OpenRead(archive);var sha=Convert.ToHexString(await SHA256.HashDataAsync(stream));
    var manifest=new ReleaseManifest(1,ProductVersion.Current,Path.GetFileName(archive),sha,stream.Length);manifest.Validate();
    var data=JsonSerializer.SerializeToUtf8Bytes(manifest);var signature=key.SignData(data,HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence);
    await File.WriteAllBytesAsync(Path.Combine(output,"update.json"),data);await File.WriteAllBytesAsync(Path.Combine(output,"update.json.sig"),signature);
    await File.WriteAllTextAsync(Path.Combine(output,"SHA256SUMS.txt"),sha+"  "+manifest.Asset+Environment.NewLine);
    Console.WriteLine("Signed update manifest verified against embedded public key; version "+manifest.Version);
}finally{CryptographicOperations.ZeroMemory(privateKey);Environment.SetEnvironmentVariable("UPDATE_SIGNING_KEY",null);}
