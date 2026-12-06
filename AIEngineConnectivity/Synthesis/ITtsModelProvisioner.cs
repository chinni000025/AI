namespace AIEngineConnectivity.Synthesis
{
    public interface ITtsModelProvisioner
    {
        Task<KokoroModelPaths> InitializeAsync(CancellationToken cancellationToken = default);
    }
}
