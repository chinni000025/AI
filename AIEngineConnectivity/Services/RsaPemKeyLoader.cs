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
            var rsa = RSA.Create();
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    throw new FileNotFoundException("RSA key file was not found.", path);

                rsa.ImportFromPem(File.ReadAllText(path));
                return rsa;
            }
            catch
            {
                rsa.Dispose();
                var type = privateKey ? "private" : "public";
                throw new InvalidOperationException($"The RSA {type} key at '{path}' is missing or invalid.");
            }
        }
    }
}
