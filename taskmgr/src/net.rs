//! Network adapters (send/receive rates, link speed, address) and the TCP/UDP connection table with owning PIDs.

use crate::util::{from_pwstr, read, Aligned, Json};
use std::collections::HashMap;
use std::net::{Ipv4Addr, Ipv6Addr};
use std::time::Instant;
use windows::Win32::NetworkManagement::IpHelper::{
    GetAdaptersAddresses, GetExtendedTcpTable, GetExtendedUdpTable, GetIfEntry2, GAA_FLAG_SKIP_ANYCAST,
    GAA_FLAG_SKIP_DNS_SERVER, GAA_FLAG_SKIP_MULTICAST, IP_ADAPTER_ADDRESSES_LH, MIB_IF_ROW2, TCP_TABLE_OWNER_PID_ALL,
    UDP_TABLE_OWNER_PID,
};
use windows::Win32::NetworkManagement::Ndis::IfOperStatusUp;
use windows::Win32::Networking::WinSock::{AF_INET, AF_INET6, AF_UNSPEC, SOCKADDR_IN};

const VIRTUAL_MARKERS: &[&str] = &[
    "hyper-v", "vethernet", "virtual", "vmware", "virtualbox", "tap-", "wireguard", "vpn", "bluetooth", "npcap",
    "loopback", "teredo", "isatap", "wi-fi direct", "miniport", "pseudo", "wsl", "docker", "tun",
];
const FILTER_MARKERS: &[&str] =
    &["lightweight filter", "light-weight filter", "packet scheduler", "wfp", "mac layer", "qos", "-0000", "native mac"];

pub struct Nics {
    last: HashMap<String, (u64, u64, Instant)>,
}

impl Nics {
    pub fn new() -> Self {
        Self { last: HashMap::new() }
    }

    pub fn sample(&mut self, json: &mut Json, include_virtual: bool) {
        json.array("n");
        let flags = GAA_FLAG_SKIP_ANYCAST | GAA_FLAG_SKIP_MULTICAST | GAA_FLAG_SKIP_DNS_SERVER;
        let mut buffer = Aligned::new(32 * 1024);
        let mut size = buffer.len() as u32;
        let mut status = 0u32;
        for _ in 0..4 {
            status = unsafe {
                GetAdaptersAddresses(AF_UNSPEC.0 as u32, flags, None, Some(buffer.ptr().cast()), &mut size)
            };
            if status != 111 {
                break; // ERROR_BUFFER_OVERFLOW
            }
            buffer.grow(size as usize);
            size = buffer.len() as u32;
        }
        if status == 0 {
            let mut adapter = buffer.ptr() as *const IP_ADAPTER_ADDRESSES_LH;
            while !adapter.is_null() {
                let item = unsafe { &*adapter };
                adapter = item.Next;
                let kind = item.IfType;
                if kind == 24 || kind == 131 || item.OperStatus != IfOperStatusUp {
                    continue;
                }
                let name = unsafe { from_pwstr(item.FriendlyName.0) };
                let description = unsafe { from_pwstr(item.Description.0) };
                let (lower_name, lower_description) = (name.to_lowercase(), description.to_lowercase());
                let has = |markers: &[&str]| markers.iter().any(|m| lower_name.contains(m) || lower_description.contains(m));
                if has(FILTER_MARKERS) {
                    continue;
                }
                let physical = matches!(kind, 6 | 71 | 117 | 62 | 69);
                if !include_virtual && (!physical || has(VIRTUAL_MARKERS)) {
                    continue;
                }
                let id = unsafe { item.AdapterName.to_string() }.unwrap_or_default();
                let mut row = MIB_IF_ROW2 { InterfaceLuid: item.Luid, ..Default::default() };
                let (sent, received) = if unsafe { GetIfEntry2(&mut row) }.is_ok() { (row.OutOctets, row.InOctets) } else { (0, 0) };
                let now = Instant::now();
                let (mut send, mut receive) = (0f64, 0f64);
                if let Some((last_sent, last_received, at)) = self.last.get(&id) {
                    let seconds = now.duration_since(*at).as_secs_f64().max(0.2);
                    send = (sent.saturating_sub(*last_sent) * 8) as f64 / seconds;
                    receive = (received.saturating_sub(*last_received) * 8) as f64 / seconds;
                }
                self.last.insert(id.clone(), (sent, received, now));
                let mut address = String::new();
                let mut unicast = item.FirstUnicastAddress;
                while !unicast.is_null() {
                    let entry = unsafe { &*unicast };
                    unicast = entry.Next;
                    let socket = entry.Address.lpSockaddr;
                    if !socket.is_null() && unsafe { (*socket).sa_family } == AF_INET {
                        let v4 = unsafe { &*(socket as *const SOCKADDR_IN) };
                        address = Ipv4Addr::from(u32::from_be(unsafe { v4.sin_addr.S_un.S_addr })).to_string();
                        break;
                    }
                }
                json.begin_object();
                json.str("id", &id);
                json.str("n", &name);
                json.str("k", if kind == 71 { "Wi-Fi" } else { "Ethernet" });
                json.num("s", send);
                json.num("r", receive);
                json.int("sp", item.TransmitLinkSpeed.min(i64::MAX as u64) as i64);
                json.str("a", &address);
                json.end_object();
            }
        }
        json.end_array();
    }
}

const STATES: [&str; 13] = [
    "", "Closed", "Listening", "SYN sent", "SYN received", "Established", "FIN wait 1", "FIN wait 2", "Close wait",
    "Closing", "Last ACK", "Time wait", "Delete TCB",
];

fn port(value: u32) -> u16 {
    u16::from_be((value & 0xFFFF) as u16)
}

fn v4(bytes: &[u8], at: usize) -> String {
    Ipv4Addr::from(u32::from_be(read::<u32>(bytes, at))).to_string()
}

fn v6(bytes: &[u8], at: usize) -> String {
    Ipv6Addr::from(read::<[u8; 16]>(bytes, at)).to_string()
}

fn table(family: u16, tcp: bool) -> Option<Aligned> {
    let mut size = 0u32;
    let call = |buffer: Option<*mut core::ffi::c_void>, size: &mut u32| unsafe {
        if tcp {
            GetExtendedTcpTable(buffer, size, false, family as u32, TCP_TABLE_OWNER_PID_ALL, 0)
        } else {
            GetExtendedUdpTable(buffer, size, false, family as u32, UDP_TABLE_OWNER_PID, 0)
        }
    };
    call(None, &mut size);
    for _ in 0..4 {
        let mut buffer = Aligned::new(size as usize + 4096);
        let mut length = buffer.len() as u32;
        match call(Some(buffer.ptr().cast()), &mut length) {
            0 => return Some(buffer),
            122 => size = length,
            _ => return None,
        }
    }
    None
}

pub fn connections(json: &mut Json) {
    json.array("c");
    for family in [AF_INET.0, AF_INET6.0] {
        let six = family == AF_INET6.0;
        if let Some(buffer) = table(family, true) {
            let bytes = buffer.bytes();
            let count = read::<u32>(bytes, 0) as usize;
            let size = if six { 56 } else { 24 };
            for index in 0..count {
                let row = 4 + index * size;
                let (local, remote, state, pid) = if six {
                    (
                        format!("{}:{}", v6(bytes, row), port(read::<u32>(bytes, row + 20))),
                        format!("{}:{}", v6(bytes, row + 24), port(read::<u32>(bytes, row + 44))),
                        read::<u32>(bytes, row + 48),
                        read::<u32>(bytes, row + 52),
                    )
                } else {
                    (
                        format!("{}:{}", v4(bytes, row + 4), port(read::<u32>(bytes, row + 8))),
                        format!("{}:{}", v4(bytes, row + 12), port(read::<u32>(bytes, row + 16))),
                        read::<u32>(bytes, row),
                        read::<u32>(bytes, row + 20),
                    )
                };
                json.begin_array();
                json.item_num(pid as f64);
                json.item_str(if six { "TCP6" } else { "TCP" });
                json.item_str(&local);
                json.item_str(&remote);
                json.item_str(STATES.get(state as usize).copied().unwrap_or(""));
                json.end_array();
            }
        }
        if let Some(buffer) = table(family, false) {
            let bytes = buffer.bytes();
            let count = read::<u32>(bytes, 0) as usize;
            let size = if six { 28 } else { 12 };
            for index in 0..count {
                let row = 4 + index * size;
                let (local, pid) = if six {
                    (format!("{}:{}", v6(bytes, row), port(read::<u32>(bytes, row + 20))), read::<u32>(bytes, row + 24))
                } else {
                    (format!("{}:{}", v4(bytes, row), port(read::<u32>(bytes, row + 4))), read::<u32>(bytes, row + 8))
                };
                json.begin_array();
                json.item_num(pid as f64);
                json.item_str(if six { "UDP6" } else { "UDP" });
                json.item_str(&local);
                json.item_str("*");
                json.item_str("");
                json.end_array();
            }
        }
    }
    json.end_array();
}

/// Closes an IPv4 TCP connection by setting its state to Delete TCB. Addresses are in network byte order as
/// `u32::from_be_bytes(octets)`; ports in host order. 0, or the Windows error (5 needs elevation).
pub fn close_tcp(local_address: u32, local_port: u16, remote_address: u32, remote_port: u16) -> i32 {
    use windows::Win32::NetworkManagement::IpHelper::{SetTcpEntry, MIB_TCPROW_LH, MIB_TCPROW_LH_0, MIB_TCP_STATE_DELETE_TCB};
    let row = MIB_TCPROW_LH {
        Anonymous: MIB_TCPROW_LH_0 { State: MIB_TCP_STATE_DELETE_TCB },
        dwLocalAddr: local_address.to_be(),
        dwLocalPort: (local_port.to_be()) as u32,
        dwRemoteAddr: remote_address.to_be(),
        dwRemotePort: (remote_port.to_be()) as u32,
    };
    unsafe { SetTcpEntry(&row) as i32 }
}
