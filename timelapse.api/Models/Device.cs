using System.ComponentModel.DataAnnotations;

namespace timelapse.api{

    public class DevicePostModel
    {
        [Required]
        public string Name {get; set;}
        [Required]
        public string SerialNumber {get; set;}
        public string ShortDescription {get; set;}
        public string Description {get; set;}
    }

    // The board pushing a network config change made on its setup page - see
    // DevicesController.PostNetworkConfig. Form-encoded like the board's other uploads.
    public class NetworkConfigPostModel
    {
        [Required]
        public string SerialNumber {get; set;}
        public bool WifiEnabled {get; set;}
        public bool CellularEnabled {get; set;}
        public string? WifiSsid {get; set;}
        public string? WifiPassword {get; set;}
    }
}