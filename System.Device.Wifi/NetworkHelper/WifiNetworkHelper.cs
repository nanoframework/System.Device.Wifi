//
// Copyright (c) .NET Foundation and Contributors
// See LICENSE file in the project root for full license information.
//

using System;
using System.Device.Wifi;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Threading;

namespace nanoFramework.Networking
{
    /// <summary>
    /// Network helper class providing helper methods to assist on connecting to a Wifi network.
    /// </summary>
    public static class WifiNetworkHelper
    {
        private static ManualResetEvent _ipAddressAvailable;
        private static ManualResetEvent _networkReady = new(false);
        private static bool _requiresDateTime;

        private static string _ssid;
        private static string _password;
        private static WifiAdapter _wifi = null;
        private static WifiReconnectionKind _reconnectionKind;
        private static IPConfiguration _ipConfiguration;

        private static NetworkHelperStatus _networkHelperStatus = NetworkHelperStatus.None;
        private static Exception _helperException;

        // defaulting to Ethernet
        private static NetworkInterfaceType _workingNetworkInterface = NetworkInterfaceType.Wireless80211;

        /// <summary>
        /// This flag will make sure there is only one and only one call to the event-based helper methods.
        /// </summary>
        private static bool _helperInstanciated = false;

        /// <summary>
        /// Event signaling that networking it's ready.
        /// </summary>
        /// <remarks>
        /// The conditions for this are setup in the call to <see cref="WifiNetworkHelper.SetupNetworkHelper"/>. 
        /// It will be a composition of network connected, IpAddress available and valid system <see cref="DateTime"/>.
        /// <para>
        /// When using <see cref="SetupNetworkHelper(bool)"/>, this event is reset when the connection is lost
        /// and re-signaled when it is restored, accurately reflecting live network state.
        /// </para>
        /// </remarks>
        public static ManualResetEvent NetworkReady => _networkReady;

        /// <summary>
        /// Status of NetworkHelper.
        /// </summary>
        public static NetworkHelperStatus Status => _networkHelperStatus;

        /// <summary>
        /// Exception that occurred when waiting for the network to become ready.
        /// </summary>
        public static Exception HelperException { get => _helperException; internal set => _helperException = value; }

        /// <summary>
        /// This method will setup the network configurations so that the <see cref="NetworkReady"/> event will fire when the required conditions are met.
        /// That will be the network connection to be up, having a valid IpAddress and optionally for a valid date and time to become available.
        /// </summary>
        /// <param name="requiresDateTime">Set to <see langword="true"/> if valid date and time are required.</param>
        /// <exception cref="InvalidOperationException">If called more than once without an intervening call to <see cref="Reset"/>.</exception>
        /// <exception cref="NotSupportedException">There is no network interface configured. Open the 'Edit Network Configuration' in Device Explorer and configure one.</exception>
        public static void SetupNetworkHelper(bool requiresDateTime = false)
        {
            _requiresDateTime = requiresDateTime;

            SetupHelper(true);

            // fire working thread
            new Thread(WorkingThread).Start();
        }

        /// <summary>
        /// This method will setup the network configurations so that the <see cref="NetworkReady"/> event will fire when the required conditions are met.
        /// That will be the network connection to be up, having a valid IpAddress and optionally for a valid date and time to become available.
        /// </summary>
        /// <param name="ipConfiguration">The static IP configuration you want to apply.</param>
        /// <param name="requiresDateTime">Set to <see langword="true"/> if valid date and time are required.</param>
        /// <exception cref="InvalidOperationException">If called more than once without an intervening call to <see cref="Reset"/>.</exception>
        /// <exception cref="NotSupportedException">There is no network interface configured. Open the 'Edit Network Configuration' in Device Explorer and configure one.</exception>
        public static void SetupNetworkHelper(
            IPConfiguration ipConfiguration,
            bool requiresDateTime = false)
        {
            _requiresDateTime = requiresDateTime;
            _ipConfiguration = ipConfiguration;

            SetupHelper(true);

            // fire working thread
            new Thread(WorkingThread).Start();
        }

        /// <summary>
        /// This method will setup the network configurations so that the <see cref="NetworkReady"/> event will fire when the required conditions are met.
        /// That will be the network connection to be up, having a valid IpAddress and optionally for a valid date and time to become available.
        /// </summary>
        /// <param name="requiresDateTime">Set to <see langword="true"/> if valid date and time are required.</param>
        /// <param name="ssid">The SSID of the network you are trying to connect to.</param>
        /// <param name="password">The password associated to the SSID of the network you are trying to connect to.</param>
        /// <param name="reconnectionKind">The <see cref="WifiReconnectionKind"/> to setup for the connection.</param>
        /// <exception cref="InvalidOperationException">If called more than once without an intervening call to <see cref="Reset"/>.</exception>
        /// <exception cref="NotSupportedException">There is no network interface configured. Open the 'Edit Network Configuration' in Device Explorer and configure one.</exception>
        public static void SetupNetworkHelper(
            string ssid,
            string password,
            WifiReconnectionKind reconnectionKind = WifiReconnectionKind.Automatic,
            bool requiresDateTime = false)
        {
            _requiresDateTime = requiresDateTime;
            _ssid = ssid;
            _password = password;
            _reconnectionKind = reconnectionKind;

            SetupHelper(true);

            // fire working thread
            new Thread(WorkingThread).Start();
        }

        /// <summary>
        /// Disconnect from the network.
        /// </summary>
        public static void Disconnect()
        {
            _wifi?.Disconnect();
            _wifi?.Dispose();
            _wifi = null;
        }

        /// <summary>
        /// Gets the Wifi Adapter.
        /// </summary>
        public static WifiAdapter WifiAdapter { get => _wifi; }

        /// <summary>
        /// This method will connect the network with DHCP enabled, for your SSID and try to connect to it with the credentials you've passed. The SSID and password are saved
        /// only if the device already has a Wi-Fi configuration stored for this interface; otherwise nothing is saved and the connection still goes ahead.
        /// This method is retryable and can be called multiple times after a previous call times out or fails.
        /// </summary>
        /// <param name="ssid">The SSID of the network you are trying to connect to.</param>
        /// <param name="password">The password associated to the SSID of the network you are trying to connect to.</param>
        /// <param name="reconnectionKind">The <see cref="WifiReconnectionKind"/> to setup for the connection.</param>
        /// <param name="requiresDateTime">Set to <see langword="true"/> if valid date and time are required.</param>
        /// <param name="wifiAdapterId">The index of the Wifi adapter to be used. Relevant only if there are multiple Wifi adapters.</param>
        /// <param name="token">A <see cref="CancellationToken"/> used for timing out the operation.</param>
        /// <returns><see langword="true"/> on success. On failure returns <see langword="false"/> and details with the cause of the failure are made available in the <see cref="Status"/> property</returns>
        public static bool ConnectDhcp(
            string ssid,
            string password,
            WifiReconnectionKind reconnectionKind = WifiReconnectionKind.Automatic,
            bool requiresDateTime = false,
            int wifiAdapterId = 0,
            CancellationToken token = default)
            => ScanAndConnect(
                ssid,
                password,
                null,
                false,
                reconnectionKind,
                requiresDateTime,
                wifiAdapterId,
                token);

        /// <summary>
        /// This method will connect the network with the static IP address you are providing, for your SSID and try to connect to it with the credentials you've passed. The SSID and password are saved
        /// only if the device already has a Wi-Fi configuration stored for this interface; otherwise nothing is saved and the connection still goes ahead.
        /// This method is retryable and can be called multiple times after a previous call times out or fails.
        /// </summary>
        /// <param name="ssid">The SSID you are trying to connect to.</param>
        /// <param name="password">The password associated to the SSID you are trying to connect to.</param>
        /// <param name="ipConfiguration">The static IPv4 configuration to apply to the Wifi network interface.</param>
        /// <param name="reconnectionKind">The <see cref="WifiReconnectionKind"/> to setup for the connection.</param>
        /// <param name="requiresDateTime">Set to <see langword="true"/> if valid date and time are required.</param>
        /// <param name="WifiAdapter">The index of the Wifi adapter to be used. Relevant only if there are multiple Wifi adapters.</param>
        /// <param name="token">A <see cref="CancellationToken"/> used for timing out the operation.</param>
        /// <returns><see langword="true"/> on success. On failure returns <see langword="false"/> and details with the cause of the failure are made available in the <see cref="Status"/> property</returns>
        public static bool ConnectFixAddress(
            string ssid,
            string password,
            IPConfiguration ipConfiguration,
            WifiReconnectionKind reconnectionKind = WifiReconnectionKind.Automatic,
            bool requiresDateTime = false,
            int WifiAdapter = 0,
            CancellationToken token = default)
            => ScanAndConnect(
                ssid,
                password,
                ipConfiguration,
                false,
                reconnectionKind,
                requiresDateTime,
                WifiAdapter,
                token);

        /// <summary>
        /// This method will scan and connect the network with DHCP enabled, for your SSID and try to connect to it with the credentials you've passed. The SSID and password are saved
        /// only if the device already has a Wi-Fi configuration stored for this interface; otherwise nothing is saved and the connection still goes ahead. 
        /// This method is retryable and can be called multiple times after a previous call times out or fails.
        /// </summary>
        /// <param name="ssid">The SSID you are trying to connect to.</param>
        /// <param name="password">The password associated to the SSID you are trying to connect to.</param>
        /// <param name="reconnectionKind">The reconnection type to the network.</param>
        /// <param name="requiresDateTime">Set to <see langword="true"/> if valid date and time are required.</param>
        /// <param name="WifiAdapter">The index of the Wifi adapter to be used. Relevant only if there are multiple Wifi adapters.</param>
        /// <param name="token">A <see cref="CancellationToken"/> used for timing out the operation.</param>
        /// <returns><see langword="true"/> on success. On failure returns <see langword="false"/> and details with the cause of the failure are made available in the <see cref="Status"/> property</returns>
        public static bool ScanAndConnectDhcp(
            string ssid,
            string password,
            WifiReconnectionKind reconnectionKind = WifiReconnectionKind.Automatic,
            bool requiresDateTime = false,
            int WifiAdapter = 0,
            CancellationToken token = default)
            => ScanAndConnect(
                ssid,
                password,
                null,
                true,
                reconnectionKind,
                requiresDateTime,
                WifiAdapter,
                token);

        /// <summary>
        /// Waits for the platform's automatic WiFi reconnection to produce a valid IP address.
        /// This method does not actively send join credentials to the access point.
        /// It relies on the <see cref="WifiReconnectionKind.Automatic"/> behaviour previously configured
        /// when calling <see cref="ConnectDhcp"/> or <see cref="ConnectFixAddress"/>.
        /// </summary>
        /// <remarks>
        /// Use this method only when the device credentials are already stored and the platform is expected
        /// to reconnect automatically. If you need an explicit reconnect with credentials, call
        /// <see cref="ConnectDhcp"/> or <see cref="ConnectFixAddress"/> instead.
        /// This method is retryable and can be called multiple times.
        /// </remarks>
        /// <param name="requiresDateTime">Set to <see langword="true"/> if valid date and time are required.</param>
        /// <param name="wifiAdapterId">The index of the Wifi adapter to be used. Relevant only if there are multiple Wifi adapters.</param>
        /// <param name="token">A <see cref="CancellationToken"/> used for timing out the operation.</param>
        /// <returns><see langword="true"/> on success. On failure returns <see langword="false"/> and details with the cause of the failure are made available in the <see cref="Status"/> property</returns>
        public static bool Reconnect(
            bool requiresDateTime = false,
            int wifiAdapterId = 0,
            CancellationToken token = default)
        {
            try
            {
                _wifi = WifiAdapter.FindAllAdapters()[wifiAdapterId];

                return NetworkHelper.InternalWaitNetworkAvailable(
                    _workingNetworkInterface,
                    ref _networkHelperStatus,
                    false,
                    token,
                    requiresDateTime);
            }
            catch (Exception ex)
            {
                _networkHelperStatus = NetworkHelperStatus.ExceptionOccurred;
                HelperException = ex;

                return false;
            }
        }

        /// <summary>
        /// Resets the WifiNetworkHelper to its initial state, allowing <see cref="SetupNetworkHelper(bool)"/> to be called again
        /// or the network configuration to be changed.
        /// </summary>
        /// <remarks>
        /// Call this before switching to a different WiFi network or restarting the event-based helper.
        /// This method does not disconnect the WiFi adapter; call <see cref="Disconnect"/> first if needed.
        /// </remarks>
        public static void Reset()
        {
            // deregister event handler to prevent a handler leak
            NetworkChange.NetworkAddressChanged -= AddressChangedCallback;

            _helperInstanciated = false;
            _ipAddressAvailable = null;
            _networkReady = new(false);
            _requiresDateTime = false;
            _networkHelperStatus = NetworkHelperStatus.None;
            _helperException = null;
            _ipConfiguration = null;
            _ssid = null;
            _password = null;

            // reset the underlying NetworkHelper as well
            NetworkHelper.Reset();
        }

        private static bool ScanAndConnect(
            string ssid,
            string password,
            IPConfiguration ipConfiguration,
            bool scan,
            WifiReconnectionKind reconnectionKind,
            bool setDateTime,
            int wifiAdapterId,
            CancellationToken token)
        {
            try
            {
                _ssid = ssid;
                _password = password;
                _wifi = WifiAdapter.FindAllAdapters()[wifiAdapterId];
                _reconnectionKind = reconnectionKind;
                _ipConfiguration = ipConfiguration;
                bool isAlreadyConnected = false;

                // Check if we are already connected
                // need to 
                _workingNetworkInterface = NetworkInterfaceType.Wireless80211;

                if (NetworkHelperInternal.CheckIP(
                    _workingNetworkInterface,
                    _ipConfiguration))
                {
                    // Check if it's already the correct network
                    NetworkInterface[] nis = NetworkInterface.GetAllNetworkInterfaces();

                    foreach (NetworkInterface ni in nis)
                    {
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                        {
                            Wireless80211Configuration wc = GetStoredWifiConfiguration(ni);

                            // Let's make sure this configuration is saved
                            if (wc != null && wc.Ssid == _ssid)
                            {
                                isAlreadyConnected = true;

                                break;
                            }
                        }
                    }

                    if (!isAlreadyConnected)
                    {
                        _wifi.Disconnect();
                        isAlreadyConnected = false;
                    }
                }

                if (!isAlreadyConnected)
                {
                    // Set up the AvailableNetworksChanged event to pick up when scan has completed
                    if (scan)
                    {
                        _wifi.AvailableNetworksChanged += WifiAvailableNetworksChanged;

                        Debug.WriteLine("starting Wifi scan");
                        _wifi.ScanAsync();
                    }
                    else
                    {
                        NetworkInterface[] nis = NetworkInterface.GetAllNetworkInterfaces();

                        foreach (NetworkInterface ni in nis)
                        {
                            if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                            {
                                _wifi.Disconnect();

                                // Make sure we store the configuration
                                StoreWifiConfiguration(ni);

                                if (_ipConfiguration != null)
                                {
                                    ni.EnableStaticIPv4(
                                        _ipConfiguration.IPAddress,
                                        _ipConfiguration.IPSubnetMask,
                                        _ipConfiguration.IPGatewayAddress);

                                    if (_ipConfiguration.IPDns != null
                                        && _ipConfiguration.IPDns.Length > 0)
                                    {
                                        ni.EnableStaticIPv4Dns(_ipConfiguration.IPDns);
                                    }
                                }
                                else
                                {
                                    if (ni.IsDhcpEnabled)
                                    {
                                        ni.EnableDhcp();
                                    }
                                    else
                                    {
                                        // setup static IPv4 with network config
                                        ni.EnableStaticIPv4(
                                            ni.IPv4Address,
                                            ni.IPv4SubnetMask,
                                            ni.IPv4GatewayAddress);

                                        // check if static DNS is to be configured
                                        if (ni.IPv4DnsAddresses.Length > 0)
                                        {
                                            ni.EnableStaticIPv4Dns(ni.IPv4DnsAddresses);
                                        }
                                    }
                                }

                                _wifi.Connect(_ssid, _reconnectionKind, _password);

                                break;
                            }
                        }
                    }
                }

                return NetworkHelper.InternalWaitNetworkAvailable(
                    _workingNetworkInterface,
                    ref _networkHelperStatus,
                    false,
                    token,
                    setDateTime);
            }
            catch (Exception ex)
            {
                _networkHelperStatus = NetworkHelperStatus.ExceptionOccurred;
                HelperException = ex;

                return false;
            }
        }

        private static void StoreWifiConfiguration(NetworkInterface ni)
        {
            Wireless80211Configuration wc = GetStoredWifiConfiguration(ni);

            // No stored profile for this interface (e.g. after a mass erase) is a valid state: there is nothing to update
            if (wc == null)
            {
                return;
            }

            // Let's make sure this configuration is saved
            wc.Ssid = _ssid;
            wc.Password = _password;

            wc.SaveConfiguration();
        }

        /// <summary>
        /// Gets the stored Wi-Fi configuration for a network interface.
        /// </summary>
        /// <param name="ni">The wireless network interface.</param>
        /// <returns>The stored configuration whose Id matches the interface's SpecificConfigId, or <see langword="null"/> if the device has none.</returns>
        private static Wireless80211Configuration GetStoredWifiConfiguration(NetworkInterface ni)
        {
            // SpecificConfigId is the Id of the associated configuration, not an index into the array
            foreach (Wireless80211Configuration configuration in Wireless80211Configuration.GetAllWireless80211Configurations())
            {
                if (configuration.Id == ni.SpecificConfigId)
                {
                    return configuration;
                }
            }

            return null;
        }

        private static void WifiAvailableNetworksChanged(WifiAdapter sender, object e)
        {
            Debug.WriteLine("Wifi_AvailableNetworksChanged - get report");

            // Get Report of all scanned Wifi networks
            WifiNetworkReport report = sender.NetworkReport;

            // Enumerate though networks looking for our network
            foreach (WifiAvailableNetwork net in report.AvailableNetworks)
            {
                // Show all networks found
                Debug.WriteLine($"Net SSID :{net.Ssid},  BSSID : {net.Bsid},  rssi : {net.NetworkRssiInDecibelMilliwatts},  signal : {net.SignalBars}");

                // If its our Network then try to connect
                if (net.Ssid == _ssid)
                {
                    // Disconnect in case we are already connected
                    sender.Disconnect();

                    // get the first interface
                    NetworkInterface[] nis = NetworkInterface.GetAllNetworkInterfaces();
                    NetworkInterface ni = null;
                    foreach (NetworkInterface n in nis)
                    {
                        if (n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                        {
                            ni = n;
                            break;
                        }
                    }

                    // sanity check
                    if (ni == null)
                    {
                        return;
                    }

                    ni.EnableAutomaticDns();

                    if (_ipConfiguration == null)
                    {
                        ni.EnableDhcp();
                    }
                    else
                    {
                        ni.EnableStaticIPv4(_ipConfiguration.IPAddress, _ipConfiguration.IPSubnetMask, _ipConfiguration.IPGatewayAddress);
                    }

                    // Connect to network
                    WifiConnectionResult result = sender.Connect(net, _reconnectionKind, _password);

                    // Display status
                    if (result.ConnectionStatus == WifiConnectionStatus.Success)
                    {
                        sender.AvailableNetworksChanged -= WifiAvailableNetworksChanged;
                        StoreWifiConfiguration(ni);
                        return;
                    }
                    else
                    {
                        _networkHelperStatus = NetworkHelperStatus.ErrorConnetingToWiFiWhileScanning;
                    }
                }
            }
        }

        private static void WorkingThread()
        {
            // check if we have an IP
            if (!NetworkHelperInternal.CheckIP(
                _workingNetworkInterface,
                _ipConfiguration))
            {
                // wait here until we have an IP address
                _ipAddressAvailable.WaitOne();
            }

            if (_requiresDateTime)
            {
                // wait until there is a valid DateTime
                NetworkHelperInternal.WaitForValidDateTime();
            }

            // all conditions met
            _networkReady.Set();

            // update flag
            _networkHelperStatus = NetworkHelperStatus.NetworkIsReady;
        }

        /// <summary>
        /// Ensures the target Wi-Fi profile is configured and returns whether an explicit connect should be performed.
        /// </summary>
        /// <param name="nis">Network interfaces currently available.</param>
        /// <returns><see langword="true"/> when a connect should be issued after IP setup; otherwise <see langword="false"/>.</returns>
        private static bool TryPrepareWifiConnection(NetworkInterface[] nis)
        {
            if (string.IsNullOrEmpty(_ssid) || string.IsNullOrEmpty(_password))
            {
                return false;
            }

            foreach (NetworkInterface ni in nis)
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                {
                    Wireless80211Configuration wc = GetStoredWifiConfiguration(ni);

                    if (wc != null && wc.Ssid == _ssid)
                    {
                        return false;
                    }
                }
            }

            _wifi.Disconnect();

            foreach (NetworkInterface ni in nis)
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                {
                    StoreWifiConfiguration(ni);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Perform setup of the various fields and events, along with any of the required event handlers.
        /// </summary>
        /// <param name="setupEvents">Set <see langword="true"/> to setup the events and background thread. Required for the event-based approach. Not required for the CancellationToken approach.</param>
        private static void SetupHelper(bool setupEvents)
        {
            if (setupEvents)
            {
                if (_helperInstanciated)
                {
                    throw new InvalidOperationException();
                }

                // set flag
                _helperInstanciated = true;

                // setup event
                _ipAddressAvailable = new(false);

                // currently we only support one Wifi adapter, so this is it
                _wifi = WifiAdapter.FindAllAdapters()[0];

                NetworkInterface[] nis = NetworkInterface.GetAllNetworkInterfaces();

                // check if there are any network interface setup
                if (nis.Length == 0)
                {
                    _networkHelperStatus = NetworkHelperStatus.FailedNoNetworkInterface;

                    throw new NotSupportedException();
                }

                // setup handler
                NetworkChange.NetworkAddressChanged += new NetworkAddressChangedEventHandler(AddressChangedCallback);

                bool connectToWifi = TryPrepareWifiConnection(nis);

                NetworkHelperInternal.InternalSetupHelper(
                    nis,
                    _workingNetworkInterface,
                    _ipConfiguration);

                if (connectToWifi)
                {
                    // connect to Wifi
                    _wifi.Connect(
                        _ssid,
                        _reconnectionKind,
                        _password);
                }

                // update status
                _networkHelperStatus = NetworkHelperStatus.Started;
            }
            else
            {
                NetworkInterface[] nis = NetworkInterface.GetAllNetworkInterfaces();

                NetworkHelperInternal.InternalSetupHelper(
                    nis,
                    _workingNetworkInterface,
                    _ipConfiguration);

                // update status
                _networkHelperStatus = NetworkHelperStatus.Started;
            }
        }

        private static void AddressChangedCallback(object sender, EventArgs e)
        {
            if (NetworkHelperInternal.CheckIP(
                _workingNetworkInterface,
                _ipConfiguration))
            {
                if (_ipAddressAvailable != null)
                {
                    _ipAddressAvailable.Set();
                }

                // re-signal ready; check DateTime condition in case it was required
                if (!_requiresDateTime || DateTime.UtcNow.Year >= 2021)
                {
                    _networkReady.Set();
                    _networkHelperStatus = NetworkHelperStatus.NetworkIsReady;
                }
            }
            else
            {
                // IP was lost — reset signals so callers block until the connection is restored
                _networkReady.Reset();

                if (_ipAddressAvailable != null)
                {
                    _ipAddressAvailable.Reset();
                }

                _networkHelperStatus = NetworkHelperStatus.Reconnecting;
            }
        }

        /// <summary>
        /// Method to reset internal fields to their defaults.
        /// ONLY TO BE USED BY UNIT TESTS
        /// </summary>
        internal static void ResetInstance()
        {
            Reset();
        }
    }
}