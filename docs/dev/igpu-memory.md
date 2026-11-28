# iGPU memory (UMA frame buffer)

Developer notes on the two ways DockSense sets the memory reserved for the built-in GPU, and the rules around
them. Either way a change applies only after a **restart** (or a shutdown and the next start).

## ASUS: the ATKACPI interface

- `\\.\ATKACPI` opens without admin. `DeviceIoControl(0x0022240C)`, DSTS `0x53545344` (read) / DEVS `0x53564544`
  (write), device `0x000600C4` (VRAM_MEM). Source: G-Helper `AsusACPI.cs`.
- On the RC74XA (BIOS 303) the reply status is `0x00030012`: 512 MB units, Auto plus 0.5–16 GB (raw values 1, 2,
  4, 6 … 32), set to 8 GB (raw 0x10). Option `i` sits at reply offset `6 + 2i` (`IgpuMemoryOptions` decodes it).
- **Only write raw values the firmware lists.**
- **Never write the legacy `0x000600C1` (APU_MEM).** It is unsupported here and has unsafe raw values.

## AMD driver: Variable Graphics Memory through ADLX (experimental)

For devices without ATKACPI, such as the MSI Claw A8 (issue #10). `Platform/AmdAdlx`: `amdadlx64.dll` from
System32, `ADLXInitializeWithIncompatibleDriver`, `IADLXSystem3` slot 6, vtable slots from the SDK's C headers;
every use starts and ends ADLX on a thread of its own.

**What is known and what is not.** On the Ally X (driver 32.0.32015.7029, ADLX 1.5.0.124, read while at the eGPU
on 2026-11-26) the chain works up to `IsSupported`, which answers **false**: this driver does not offer VGM. So
ADLX is no fallback for ASUS devices. On an MSI Claw A8 (issue #10, 0.4.0, also ADLX 1.5.0.124) **reading works**:
current and default are Custom 8 GB, and the list has the presets Minimum / Medium / High (0.5, 8, 16 GB) plus
custom sizes 0.5 GB and 1 to 16 GB in 1 GB steps.

**The write (`SetOption`, slot 7) works there too** (issue #10, 0.4.1 on 2026-11-27, driver 32.0.32016.5, BIOS
E1T8KAMS.106): the call came back after 0.15 s, and after the restart the driver reported Custom 0.5 GB and the
adapter 512 MB of dedicated memory. It is the only device the write has run on. That report leaves two things open:

- **Does the driver restart the PC by itself?** AMD's docs and sample say so, and Claw Control's code assumes it
  does not. In that log the call came back and DockSense's own `shutdown.exe /r` followed 20 ms later, so a
  restart the driver only *asks* Windows for would have looked the same. The log tells from now on:
  `SystemPower` logs what Windows answered to DockSense's request (exit code 1115: it was already going down on
  another program's request), and the "stored" line checks `SM_SHUTTINGDOWN`. A **Change and shut down** after
  which the PC stays off settles it for that device.
- **Does it need admin?** Probably not: that copy was in a folder writable without admin and had just been
  started by the updater, which does not elevate there. The log line of a store says when DockSense runs as
  administrator, and the report has "Runs as administrator". DockSense has no elevation for it; a refusal is
  reported and nothing changes.

**One ADLX start per load of the library.** Starting ADLX again after `ADLXTerminate` while `amdadlx64.dll` is
still in the process crashes inside `ADLXInitializeWithIncompatibleDriver` with an access violation (0xC0000005),
which .NET cannot catch: the process is gone without a log line. It does not matter whether the second start is
on the same thread, or goes through `ADLXInitializeWithIncompatibleDriver2`. It reproduces on the Ally X, where
VGM is not even offered. In 0.4.0 the library was bound with `DllImport` and so never unloaded: the read after the
start was the first session, and the first store or **Copy diagnostic report** was the second and took DockSense
down (issue #10: "hang and then crash" on **Change and restart**). AMD's `ADLXHelper` frees the library after
every terminate, and so does `AmdAdlx.WithMemoryInterface` now (`NativeLibrary.TryLoad` / `Free` around each
session, no `DllImport`). If the library is still loaded after the free, further sessions are refused instead of
risking the crash.

The user chose on 2026-11-26 to ship the write blind as an **experimental** feature, said so in the UI and the
READMEs with an invitation to report issues on GitHub. One report has confirmed it since (above). Whether the
label goes is the user's call: it stays until they say so, and so do the rules below. The user does not want to
ask the reporter to run probe builds.

Hence the rules for this path (`DockSenseService.IgpuMemoryViaAmdDriver`):

- It is used only where the ASUS interface is absent.
- It is read in the background after the shell wait, never on the start path.
- Every write needs the user's go-ahead for the PC to go down (`IgpuMemoryPlanner` `alwaysAsk`; only **Change
  and restart** and **Change and shut down** are offered, never **Change** alone). If the driver does restart
  the PC by itself, a shutdown asked for becomes a restart; the confirmation says so (`ShutDown_AmdHint`).
- The size DockSense stored is remembered per boot (`IgpuMemoryBootState.StoredRaw`), because the driver is not
  known to report a pending size. The log says whether `SetOption` came back.
- Only the driver's custom sizes are offered (no Auto). A driver preset that comes to the size a profile asks
  for does not count as that size stored (`IgpuMemoryOptions.CurrentIsFixed`).
- A store has three outcomes: stored, refused, or **no answer within 10 s** (the wait is on the UI thread).
  Without an answer nothing prepared for the restart is taken back, DockSense does not restart the PC, and
  nothing else is stored or prepared until the driver answers (`_amdStoreUnanswered`). The outcome is picked up
  then (`FollowLateAmdStoreAsync`: stored means the restart toast, refused means the restart target and the
  sign-in setting go back).
- A read gives up after 15 s and is tried once more 30 s later. Only one ADLX session runs at a time: while a
  call that timed out is still inside the library, further calls fail at once.

Debug builds: `DOCKSENSE_SIMULATE_AMD_VGM=1` simulates such a driver (it reads a made-up list, storing always
fails, the real state file is left alone) to look at the flow on other hardware.

## When a size is stored

`IgpuMemoryPlanner`, per profile `igpuMemoryApply`:

- `Automatic` stores the size when the mode starts. It stays the default on ASUS (the user's decision,
  2026-11-26).
- `Ask` only offers it. Putting back the size in effect is stored without asking, except on the AMD driver path,
  where `alwaysAsk` makes every store ask.

The question is a Status card with **Change** / **Change and restart** / **Change and shut down**, plus a toast
(same tag as the restart toast, so one replaces the other). Its buttons act only while `IgpuMemoryOffer` is still
the offer the toast was shown for. It is shown even when mode change notifications are off.

A toast gets two buttons at most, because a third leaves too little room for their text: **Change** and **Change
and restart**, or on the AMD driver path, where **Change** alone is not offered, **Change and restart** and
**Change and shut down**. After **Change** the restart toast has **Shut down**.

## Restarting and shutting down

Restarting Windows or shutting it down is always the user's click (`Platform/SystemPower`, `PowerCycle`).

- **Shutting down** was asked for in issue #10: someone who leaves the dock usually packs the PC away, and a
  restart only to shut it down again is wasted. It is `shutdown.exe /s /t 0`: without `/hybrid` that is a full
  shutdown, not the hibernated one of Fast Startup. Neither request has `/f`, so apps with unsaved work can
  still hold it up.
- With a confirmation dialog: the Status cards' **Restart now**, **Shut down**, **Change and restart** and
  **Change and shut down**, and the tray's "Restart for `<mode>`" and "Shut down for `<mode>`".
- Without one, because the button is the go-ahead: **Restart now** and **Shut down** on the restart toast, and
  **Change and restart** / **Change and shut down** on the question toast.
- Windows starts DockSense for a click on an old toast, so a toast button acts only while what it offered still
  stands (a size still pending, the same offer still open).
- While an eGPU is connected, the restart dialogs (the tray's "Restart for `<mode>`" included) and toasts add a
  neutral sentence for PCs that do not start with one attached: an MSI Claw A8 with an AOOSTAR AG02 hangs at
  boot. "Restart for eGPU" without an eGPU connected says to connect it after sign-in instead
  (`RestartFor_EgpuHint`). **Never tell everyone to unplug**: the Ally X boots fine at the XG Mobile.

## "Restart for `<mode>`" and "Shut down for `<mode>`"

`IgpuRestartPlanner` lists the other modes whose iGPU memory size differs from the one in effect. The tray offers
"Restart for `<mode>`" and "Shut down for `<mode>`" for them, which store that size and the mode's FSE sign-in
setting first, so one restart is enough.

`AwaitedMode`: after such a restart the PC may come back up in another mode, because the eGPU gets connected only
after sign-in. That mode's size then stays for up to 5 minutes instead of being written back at once.

- The record of that restart, `igpu-restart.json`, is written before the size is stored. It carries the time the
  restart was asked for and, once the wait runs, the time the wait ends, so a restart of DockSense does not end
  the wait.
- A boot counts as coming from the restart when it began within 2 hours of it, without counting boots, because a
  restart can pass through several. After a shutdown (`IgpuRestartTarget.ShutDown`) the next start counts
  whenever it comes: the PC may stay off overnight.
- A restart or shutdown from the restart toast or the Status card for a size that was stored for another mode
  (its "Restart for `<mode>`" did not happen) takes over that record (`NotePowerCycleForPendingSize`).

## State files (`%LOCALAPPDATA%\DockSense`)

- `igpu-memory.json`: the size in effect in this boot session, and what DockSense stored through the driver.
- `igpu-restart.json`: the restart or shutdown asked for through DockSense, and for which mode (see `AwaitedMode`).
