using System.Security.Cryptography;

namespace AIEngineConnectivity.Services;

public static class RsaPemKeyLoader
{
    public static RSA LoadPrivateKey(string path)
    {
        var rsa = RSA.Create();

        try
        {
            var resolvedPath = ResolvePath(path);
            var pem = File.ReadAllText(resolvedPath);
            var bytes = ExtractPem(pem, out var label);

            if (label == "PRIVATE KEY")
            {
                rsa.ImportPkcs8PrivateKey(bytes, out _);
            }
            else if (label == "RSA PRIVATE KEY")
            {
                rsa.ImportRSAPrivateKey(bytes, out _);
            }
            else
            {
                throw new InvalidOperationException($"Unsupported private key type: {label}");
            }

            return rsa;
        }
        catch (Exception ex)
        {
            rsa.Dispose();

            throw new InvalidOperationException($"Invalid RSA private key: {path}", ex);
        }
    }

    public static RSA LoadPublicKey(string path)
    {
        var rsa = RSA.Create();

        try
        {
            var resolvedPath = ResolvePath(path);
            var pem = File.ReadAllText(resolvedPath);
            var bytes = ExtractPem(pem, out var label);

            if (label == "PUBLIC KEY")
            {
                rsa.ImportSubjectPublicKeyInfo(bytes, out _);
            }
            else if (label == "RSA PUBLIC KEY")
            {
                rsa.ImportRSAPublicKey(bytes, out _);
            }
            else
            {
                throw new InvalidOperationException($"Unsupported public key type: {label}");
            }

            return rsa;
        }
        catch (Exception ex)
        {
            rsa.Dispose();
            throw new InvalidOperationException($"Invalid RSA public key: {path}", ex);
        }
    }

    private static byte[] ExtractPem(string pem, out string label)
    {
        var lines = pem.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        label = lines[0].Trim().Replace("-----BEGIN ", "").Replace("-----", "");

        var base64 = string.Join("", lines.Where(line => !line.Trim().StartsWith("-----"))
                .Select(line => line.Trim()));
        return Convert.FromBase64String(base64);
    }

    private static string ResolvePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("RSA key path is empty.");

        if (Path.IsPathRooted(path))
            return path;

        if (File.Exists(path))
            return path;

        return Path.Combine(AppContext.BaseDirectory, path);
    }
}