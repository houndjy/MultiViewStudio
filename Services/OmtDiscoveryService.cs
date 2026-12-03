using libomtnet;

namespace MultiViewStudio.Services;

public static class OmtDiscoveryService
{
    public static List<string> DiscoverSources()
    {
        var results = new List<string>();
        try
        {
            var discovery = OMTDiscovery.GetInstance();
            var addresses = discovery?.GetAddresses();
            if (addresses != null)
            {
                results.AddRange(addresses.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct());
            }
        }
        catch
        {
            // Safe fallback if no LAN OMT service or native lib unavailable
        }
        return results;
    }
}
