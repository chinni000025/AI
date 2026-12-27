using System.Security.Cryptography;

namespace AIEngineConnectivity.Services
{
    public static class RsaPemKeyLoader
    {
        public static RSA LoadPrivateKey(string Path)
            => Load(Path, true);
        public static RSA LoadPublicKey(string Path)
            => Load(Path, false);

        private static RSA Load(string path, bool privateKey)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("RSA key path is empty.");

            var resolvedPath = Path.IsPathRooted(path) || File.Exists(path) ? path
                                : Path.Combine(AppContext.BaseDirectory, path);

            var rsa = RSA.Create();
            try
            {
                if (!File.Exists(resolvedPath))
                    throw new FileNotFoundException("RSA key file was not found.", resolvedPath);

                rsa.ImportFromPem(File.ReadAllText(resolvedPath));
                return rsa;
            }
            catch (Exception ex)
            {
                rsa.Dispose();
                var type = privateKey ? "private" : "public";
                throw new InvalidOperationException($"The RSA {type} key at '{resolvedPath}' is missing or invalid.", ex);
            }
        }
    }
}