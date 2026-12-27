namespace AIEngineConnectivity.Services
{
    public interface IServiceTokenIssuer
    {
        string CreateToken(IEnumerable<string>? scopes = null);
    }
}