// SPDX-License-Identifier: GPL-3.0-only
//! Special edition: standard Windows Wi-Fi Direct (WFD) capability probe.
//! No Huawei proprietary protocol is reversed - this only reads what the
//! stock Windows WLAN stack exposes, to see whether a plain WFD group could
//! carry the LAN-style DFile session between PC and phone.

#[cfg(windows)]
mod imp {
    use std::ffi::c_void;
    use windows_sys::Win32::Foundation::ERROR_SUCCESS;
    use windows_sys::Win32::NetworkManagement::WiFi::{
        WlanCloseHandle, WlanEnumInterfaces, WlanFreeMemory, WlanGetAvailableNetworkList,
        WlanGetInterfaceCapability, WlanOpenHandle, WlanScan, WLAN_INTERFACE_CAPABILITY,
        WLAN_INTERFACE_INFO, WLAN_INTERFACE_INFO_LIST, WLAN_AVAILABLE_NETWORK_LIST,
    };

    const WLAN_AVAILABLE_NETWORK_INCLUDE_ALL_MANUAL_HIDDEN_PROFILES: u32 = 0x00000001;
    const WLAN_AVAILABLE_NETWORK_INCLUDE_ALL_ADHOC_PROFILES: u32 = 0x00000002;
    const WLAN_INTERFACE_STATE_CONNECTED: i32 = 1;

    unsafe fn wide(ptr: *const u16) -> String {
        if ptr.is_null() {
            return String::new();
        }
        let mut len = 0usize;
        while *ptr.add(len) != 0 {
            len += 1;
        }
        std::slice::from_raw_parts(ptr, len)
            .iter()
            .map(|c| char::from_u32(*c as u32).unwrap_or('?'))
            .collect()
    }

    fn guid_string(g: &windows_sys::core::GUID) -> String {
        format!(
            "{:08x}-{:04x}-{:04x}-{:02x}{:02x}-{:02x}{:02x}{:02x}{:02x}{:02x}{:02x}",
            g.data1, g.data2, g.data3,
            g.data4[0], g.data4[1], g.data4[2], g.data4[3],
            g.data4[4], g.data4[5], g.data4[6], g.data4[7]
        )
    }

    pub fn run() {
        unsafe {
            let mut negotiated: u32 = 0;
            let mut handle: *mut c_void = std::ptr::null_mut();
            let rc0 = WlanOpenHandle(2, std::ptr::null(), &mut negotiated, &mut handle);
            if rc0 != ERROR_SUCCESS {
                println!("WlanOpenHandle failed: {rc0}");
                return;
            }
            let mut list: *mut WLAN_INTERFACE_INFO_LIST = std::ptr::null_mut();
            let rc = WlanEnumInterfaces(handle, std::ptr::null(), &mut list);
            if rc != ERROR_SUCCESS {
                println!("WlanEnumInterfaces failed: {rc}");
                WlanCloseHandle(handle, std::ptr::null());
                return;
            }
            let entries =
                std::slice::from_raw_parts((*list).InterfaceInfo.as_ptr(), (*list).dwNumberOfItems as usize);
            println!("WLAN interfaces: {}", entries.len());
            let mut any_p2p = false;
            for (i, iface) in entries.iter().enumerate() {
                let name = wide(iface.strInterfaceDescription.as_ptr());
                let state = iface.isState;
                println!("  [{i}] {name}  state={state}  guid={{{}}}", guid_string(&iface.InterfaceGuid));
                // Scan even when disconnected: WlanScan works on any powered interface
                // (netsh shows networks while disconnected, so must we).
                let mut cap: *mut WLAN_INTERFACE_CAPABILITY = std::ptr::null_mut();
                let rc2 = WlanGetInterfaceCapability(handle, &iface.InterfaceGuid, std::ptr::null(), &mut cap);
                if rc2 == ERROR_SUCCESS && !cap.is_null() {
                    let c = &*cap;
                    let phys = std::slice::from_raw_parts(c.dot11PhyTypes.as_ptr(), c.dwNumberOfSupportedPhys as usize);
                    let phy_list: Vec<i32> = phys.to_vec();
                    println!("      interfaceType={}  bDot11DSupported={}  PHY types: {phy_list:?}", c.interfaceType, c.bDot11DSupported);
                    WlanFreeMemory(cap as *mut c_void);
                }
                let flags = WLAN_AVAILABLE_NETWORK_INCLUDE_ALL_MANUAL_HIDDEN_PROFILES
                    | WLAN_AVAILABLE_NETWORK_INCLUDE_ALL_ADHOC_PROFILES;
                // Fresh scan: populate results while the interface is disconnected.
                let mut networks: *mut WLAN_AVAILABLE_NETWORK_LIST = std::ptr::null_mut();
                let mut rc3 = 1u32;
                for _ in 0..3 {
                    WlanScan(handle, &iface.InterfaceGuid, std::ptr::null(), std::ptr::null(), std::ptr::null());
                    std::thread::sleep(std::time::Duration::from_millis(7000));
                    if !networks.is_null() {
                        WlanFreeMemory(networks as *mut c_void);
                        networks = std::ptr::null_mut();
                    }
                    rc3 = WlanGetAvailableNetworkList(handle, &iface.InterfaceGuid, flags, std::ptr::null(), &mut networks);
                    if rc3 == ERROR_SUCCESS && !networks.is_null() && (*networks).dwNumberOfItems > 0 {
                        break;
                    }
                }
                if rc3 == ERROR_SUCCESS && !networks.is_null() {
                    let n = &*networks;
                    let items = std::slice::from_raw_parts(n.Network.as_ptr(), n.dwNumberOfItems as usize);
                    println!("      visible networks: {}", items.len());
                    for net in items.iter().take(60) {
                        let bss = net.dot11BssType;
                        let len = net.dot11Ssid.uSSIDLength as usize;
                        let mut ssid = String::new();
                        if len > 0 && len <= 32 {
                            ssid = String::from_utf8_lossy(&net.dot11Ssid.ucSSID[..len]).into_owned();
                        }
                        // dot11_BSS_type_independent = ad hoc / P2P-style networks
                        if bss == 3 {
                            any_p2p = true;
                        }
                        println!(
                            "      bss={bss}  ssid={ssid:?}  signal={}%",
                            net.wlanSignalQuality
                        );
                    }
                    WlanFreeMemory(networks as *mut c_void);
                }
            }
            if !any_p2p {
                println!();
                println!("No P2P/IBSS network visible right now.");
                println!("Open Huawei Share discovery on the phone, keep the screen on, then run --wfd-probe again.");
                println!("If the phone broadcasts standard WFD beacons, it will appear in the P2P list above.");
            }
            WlanFreeMemory(list as *mut c_void);
            WlanCloseHandle(handle, std::ptr::null());
        }
    }
}

#[cfg(windows)]
pub fn probe() {
    println!("== nekodrop-huawei-edition Wi-Fi Direct capability probe ==");
    imp::run();
}

#[cfg(not(windows))]
pub fn probe() {
    println!("Wi-Fi Direct probe is Windows-only");
}
