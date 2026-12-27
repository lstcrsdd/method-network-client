<div align="center">

# Method

**A VPN client that decides for itself which way to send your traffic.**

[![License](https://img.shields.io/badge/license-GPL--3.0--or--later-blue)](LICENSE)
[![Platforms](https://img.shields.io/badge/platforms-macOS%20·%20Android%20·%20Windows-lightgrey)](#status)
[![Status](https://img.shields.io/badge/status-early%20development-orange)](#status)

[Русский](README.md) · **English**

[Downloads](https://github.com/lstcrsdd/method-network-client/releases) · [Build](BUILDING.md) · [Report a bug](https://github.com/lstcrsdd/method-network-client/issues/new/choose)

</div>

---

## What this is

A client for **your own** servers. No bundled subscriptions, no third-party
nodes: paste your links or a subscription URL and it works.

Supports **Hysteria2**, **VLESS + Reality** (Vision and gRPC), **Trojan**
and **Shadowsocks-2022**.

Choose a server manually or let Method select one. A **route** combines
a server with a transport. Both influence connection quality.

## Comparing routes

We measured eight rounds of 20 requests through each tunnel from a datacentre
uplink. All requests in this sample succeeded.

| Node | Transport | Median | p95 | Jitter |
|---|---|---:|---:|---:|
| Finland | Reality gRPC | **65 ms** | 135 ms | 19 ms |
| Finland | Reality Vision | **209 ms** | 652 ms | 125 ms |
| USA | Hysteria2 | 143 ms | 150 ms | 3 ms |
| USA | Reality gRPC | 143 ms | 150 ms | **1 ms** |
| USA | Reality Vision | 415 ms | 906 ms | 61 ms |
| USA | Trojan | 417 ms | 944 ms | 32 ms |

The first two rows use the same machine in Finland. Changing the transport
increased median latency from 65 to 209 ms. Two US routes had the same median
but different jitter. Your network and time of day will affect the result.

The [shared core](core/method-core/src/score.rs) scores routes differently for
calls, browsing, video and bulk transfers. Available measurements and automatic
selection vary by platform and connection mode. Profiles that depend on the
same server or transport may fail together. Test your backup profile in advance.

## How it works

```mermaid
flowchart TD
    UI["User interface"] --> PR["Profiles and policies"]
    PR --> PE["Policy Engine<br/><i>what should happen</i>"]
    HE["Health Engine<br/><i>how routes feel</i>"] --> RE
    PE --> RE["Routing Engine<br/><i>what is bound where, now</i>"]
    RE --> TP["Transports<br/><i>Hysteria2 · Reality · Trojan · Shadowsocks · direct</i>"]
```

Rules determine which traffic uses the tunnel and which goes directly.
In multi-route mode the core can move new connections to another server.
Existing connections may need to reconnect after a failure.

## Privacy limits

- Your network operator can see the VPN endpoint and connection. Websites
  can still recognise your account or cookies.
- Direct exceptions expose your usual public IP. Resolving a server address
  or a direct destination may use DNS outside the tunnel.
- Subscription providers receive update requests. The desktop apps send a
  device identifier to the original HTTPS provider and may send the computer
  name. Only import sources you trust.
- Tunnel failures and intentional disconnects need separate checks. See
  the [release checklist](QUALITY.md) and [security reporting policy](SECURITY.md).

## Status

| Platform | Version in source | Target |
|---|---|---|
| [Android](android/) | [1.1.3](https://github.com/lstcrsdd/method-network-client/releases/tag/android-v1.1.3) | Android 8+, arm64-v8a |
| [macOS](macos/) | [1.0.4](https://github.com/lstcrsdd/method-network-client/releases/tag/method-macos-v1.0.4) | macOS 14+, Apple Silicon |
| [Windows](windows/) | [1.0.10](https://github.com/lstcrsdd/method-network-client/releases/tag/method-windows-v1.0.10) | Windows 10 1809 or later, x64 |

**Android 1.1.0 uses a new signing key.** Save your subscription links and settings before uninstalling 1.0.0. [Installation notes](android/RELEASE-NOTES.md).

Source versions may be ahead of the published builds. Choose the release for
your platform and import a server link or subscription. Keep those links,
credentials and server addresses out of public issues.

## Building

See [build and test instructions](BUILDING.md) for all three platforms.
The shared Rust code lives in [core](core/). Each client needs a separate
[sing-box](https://github.com/SagerNet/sing-box) binary or Android library.

## Copyright

Copyright (C) 2026 Kovalyov Georgiy — see [COPYRIGHT](COPYRIGHT).

## Licence

Method's code is distributed under the **GNU GPL version 3 or later** — see
[LICENSE](LICENSE).

Method uses the [sing-box](https://github.com/SagerNet/sing-box) core, running
it as a **separate process** and talking to it over local HTTP. The core is not
part of this repository and is downloaded at build or first run. sing-box is
distributed under its own terms; its authors have no connection to this project,
and this project is not affiliated with them in any way.

## Standing on shoulders

Network behaviour policies and route groups are not a new idea:
[Mihomo](https://github.com/MetaCubeX/mihomo), Surge and
[Psiphon](https://github.com/Psiphon-Labs/psiphon-tunnel-core) have implemented
versions of it. Method borrows from them openly and says so. What is new here is
choosing a route by its way through the censor, not by the node's latency.
