using Utochpad.Contracts;

namespace Utochpad.Service.Protocol;

public static class UtochpadConstants
{
    public const int PtpWireSize = 32;
    public const int RadialWireSize = 3;

    // Pipe names are shared with the credential provider and the panel.
    public const string PipeCp = UtochpadNames.PipeCp;
    public const string PipeUi = UtochpadNames.PipeUi;

    public const string ServiceName = "UtochpadService";
    public const int DefaultPort = 42800;
    public const int ViiperApiPort = 32420;
    public const int ViiperUsbPort = 32421;

    // Both virtual devices live on one virtual bus at the same time. The phone
    // shows the touchpad surface and the radial knob on a single page, so the
    // two input streams have to be usable concurrently.

    // Device type names are what VIIPER expects in bus/<id>/add.
    public const string ViiperDeviceTouchpad = "ptp";
    public const string ViiperDeviceRadial = "radial";
}
