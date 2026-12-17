# LUM1 for Lumo

The TV sends native NV12 over IPv4 UDP to the configured destination port.
TCP and UDP may both use 19400. Limit UDP access to the trusted TV on the LAN.
There is no authentication or encryption. An IP filter alone does not authenticate a sender.

## Integration in lumo-rs

1. Copy only `lumo_udp.rs` to `src/capture/lumo_udp.rs`. Add `mod lumo_udp;`
   next to `mod hyperhdr;` in `src/capture/mod.rs`. The module needs Rust
   edition 2024 with let chains. It uses only std.
2. Add a selectable `Source::LumoUdp` and an IPv4 setting for the TV
   (currently 192.168.0.54). Mirror this choice in the frontend and config
   validation. Keep the existing HyperHDR TCP option. For a first local
   test you can instead temporarily route Source::HyperHdr to the new input.
3. Add `Input::LumoUdp(lumo_udp::Receiver)`. In Input::open use
   `Self::LumoUdp(lumo_udp::Receiver::bind(tv_ip, 19400)?)`. Supply the
   actual TV address as std::net::Ipv4Addr. Input::fps should return None.
   Include this source in network/live checks in capture and vision, avoid
   native camera initialization, skip calibration and use the full picture.
4. In Input::read use `Self::LumoUdp(rx) => read_udp(rx, buffer, poll)`.
   Add the following adapter in capture/mod.rs. Expose the existing
   lumo_nv12_bgr declaration as pub(super) in hyperhdr.rs, or move the
   declaration to a shared module. Match its existing C ABI.

```rust
fn read_udp(
    rx: &mut lumo_udp::Receiver,
    mut bgr: Vec<u8>,
    mut poll: impl FnMut() -> bool,
) -> anyhow::Result<Option<Pixels>> {
    while !poll() {
        let Some(f) = rx.step()? else { continue };
        let (w,h) = (f.width, f.height);
        let (y,uv) = f.nv12.split_at(w*h);
        bgr.resize(w*h*3, 0);
        // SAFETY: validated even geometry, tight Y and UV strides and w*h*3 output.
        let ok = unsafe {
            hyperhdr::lumo_nv12_bgr(
                y.as_ptr(), uv.as_ptr(), w as i32, h as i32,
                w as i32, w as i32, bgr.as_mut_ptr()
            )
        };
        anyhow::ensure!(ok, "NV12 conversion failed");
        return Ok(Some(Pixels { width: w as u32, height: h as u32, bgr }));
    }
    Ok(None)
}
```

5. Do not send TCP registration, ACKs or keepalives. Keep the socket open
   during inactivity. A None from step means continue polling, including
   after a read timeout. Only cancellation returns Ok(None) from read_udp.
   Track output FPS, Frame::recovered and Frame::interpolated_blocks on Lumo.
   Apply the existing stale-source lighting policy if frames stop entirely.
6. Start Lumo first. Allow inbound UDP/19400 on the receiving computer.
   On the TV set the **server** IP to the Lumo host (previously 192.168.0.42),
   choose Capture Screen, 240×136, unlimited FPS and Lumo UDP + FEC.
   Apply and verify 240×136 on Lumo. Local send counts cannot confirm delivery.
   Compare against Lumo UDP and HyperHDR TCP with Original NV12 on the same
   4K HDR clip. Record received FPS, stalls, CPU and dropped frames per mode.
   Large captures can produce bursts of up to 637 datagrams per frame.
   If necessary, increase SO_RCVBUF with socket2 and drain on a dedicated thread.

## Wire format

Each datagram starts with a 24-byte header. All integers are unsigned big endian.

| Offset | Bytes | Value |
|---:|---:|---|
|0|4|ASCII LUM1|
|4|4|Random sender session ID|
|8|4|Frame sequence, starts at 1, wraps modulo 2^32|
|12|2|Actual width W, even 64–960|
|14|2|Actual height H, even 36–540|
|16|2|N data packets, excluding parity|
|18|2|Index i, 0 through N−1 for data or N for parity|
|20|1|0 for UDP, 1 for UDP + FEC on every packet|
|21|3|Zero|

Use integer arithmetic. B = W × H / 4 blocks, C = W / 2 columns,
N = ceil(B / 204), S = ceil(B / N). Each payload is exactly 6 × S bytes.
For zero-based slot j in data packet i, k = i + j × N. If k ≥ B,
all six bytes are zero. Otherwise row = floor(k / C), col = (k + 7 × row) mod C.
The six bytes are the top-left, top-right, bottom-left and bottom-right
Y samples at pixel origin (2 × col, 2 × row), then U and V for this block.
The optional parity payload is the bytewise XOR of all N padded payloads.
Headers are excluded. At 240×136 each datagram is 1248 bytes including
the header. There are 40 data packets and optionally one parity packet.

## Recovery policy in the reference implementation

Only one frame is pending. Ignore duplicates, invalid geometry, stale sequences
and late parity. A new session is accepted after 250 ms of inactivity.
Publish a complete frame immediately. Recover one missing payload using parity.
At the next frame or after a 30 ms assembly deadline, try to repair up to
20% missing data packets. Average corresponding samples in intact neighbouring
blocks, using the previous clean frame for locally stable areas (sample changes
at most 8). Drop an unrecoverable frame. Tune these thresholds on the actual LAN.
The decoder accepts only packets from the configured IP when used via Receiver.
Decoder::push by itself requires caller-side IP filtering and periodic expire calls.

## Verification

From the Tizen repository root, generate deterministic fixtures with the actual
C# encoder and run the cross-language tests.

```sh
export PATH="$PWD/tv/.build-tools/dotnet:$PATH"
(cd .github/tv-service-check/Tests && dotnet run -c Release)
rustc --edition 2024 --test tv/lumo/verify.rs -o /tmp/lumo-verify
/tmp/lumo-verify
```

In the standalone ZIP run the last two commands from its extracted root.
The fixture files in .github/tv-service-check/Tests/out are synthetic.
lumo.udp contains 41 concatenated datagrams of 1248 bytes, lumo.nv12 is
the 48960-byte expected image. Verify all single losses, multiple losses,
duplicates, reordered packets, malformed headers, timeout and UDP loopback.
After integration run cargo fmt --check, cargo clippy --all-targets -- -D warnings
and cargo test --locked in lumo-rs, plus the frontend checks for any UI changes.
