using System.Runtime.InteropServices;
using Windows.Devices.Geolocation;

namespace DeskContainer.Windows;

public static class SystemLocation
{
    public static async Task<(double Latitude, double Longitude)?> TryGetAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            GeolocationAccessStatus access = await Geolocator.RequestAccessAsync().AsTask(timeout.Token);
            if (access != GeolocationAccessStatus.Allowed)
            {
                return null;
            }

            var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
            Geoposition position = await locator.GetGeopositionAsync(
                TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(10)).AsTask(timeout.Token);
            BasicGeoposition point = position.Coordinate.Point.Position;
            return (point.Latitude, point.Longitude);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or COMException or TimeoutException
            or InvalidOperationException or OperationCanceledException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}
