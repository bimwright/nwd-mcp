namespace Bimwright.Nwd.Shared.Plugin;

public sealed record PluginOptions(
    int NavisworksYear,
    bool EnableSendCode,
    int Port,
    bool ReadOnly = false,
    bool EnableToolBaker = true,
    bool EnableAdaptiveBake = true);
