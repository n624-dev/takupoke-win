using Takupoke.Core;
using Windows.Networking.Connectivity;

namespace Takupoke.Win.Platform;

/// <summary>What Windows says about the connection. No request is sent to find out.</summary>
internal static class WindowsNetwork
{
    public static NetworkPathState Current()
    {
        try
        {
            return NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel() switch
            {
                null or NetworkConnectivityLevel.None => NetworkPathState.Unsatisfied,
                NetworkConnectivityLevel.InternetAccess => NetworkPathState.Satisfied,
                _ => NetworkPathState.RequiresConnection
            };
        }
        catch { return NetworkPathState.Unknown; }
    }
}
