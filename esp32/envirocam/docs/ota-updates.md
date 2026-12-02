# Over-the-air firmware updates

EnviroCam boards can download new firmware from the API instead of being flashed over USB.
The board needs to be flashed over USB once with an OTA-capable build (this branch or later).
After that, updates go over the air.

## Releasing a build

1. Commit your firmware changes. The version is the commit hash, and a build with uncommitted changes gets `-dirty-<timestamp>` added.
2. Run `scripts/upload_firmware.py --notes "What changed"` from `esp32/envirocam`.
   This builds `T-SIM7670G-S3-Standard` and uploads it.
   It logs in with `TIMELAPSE_EMAIL` and `TIMELAPSE_PASSWORD`, or asks for them.
   Alternatively, upload `.pio/build/<env>/firmware.bin` on the website's **Firmware** page.
3. On a device's edit page, pick the version under **Firmware → Update to** and save.
   Start with one board. Move the others once it has confirmed the update.

## What the board does

On its next full sync, after its uploads, the board checks the target version.
If it differs from what it runs, the board downloads the update when all of these hold:

- the battery is at 40% or more;
- the link is WiFi, or **Allow firmware download over cellular** is ticked for the device;
- the version hasn't already failed its trial boot twice on this board.

The image goes into the idle app slot. The board checks the image's size and SHA-256, then restarts into it.

The first boot of the new firmware is a trial.
It forces a sync, and the first response from the API confirms the new firmware.
If the new firmware crashes, hangs or resets first, the bootloader goes back to the previous firmware.
If it gets through the wake without reaching the server, it rolls itself back.
The previous firmware then reports the rollback.
A version that fails twice is not tried again on that board until a new build is uploaded or the target is cleared.

The device edit page shows the version each board is running, and its last update report:
installed, updated, rolled back, or download failed.
The board's log has the details. Search for `Firmware`.

## Notes

- The firmware is about 1.2 MB: roughly 15–60 s over WiFi and 1–1.5 min over LTE.
- A failed download is retried after 30 minutes, doubling up to 6 hours. A power cycle resets that.
- The board only downloads the image its device is targeted at. The download needs the board's device secret, the same one the network config sync uses.
- The restart into a new image starts the board like a power-on: the setup AP window opens for 180 s before the trial sync.

## Testing rollback

Build an image that crashes on its trial boot, with its own version name:

```
FIRMWARE_VERSION=<hash>-crashtest PLATFORMIO_BUILD_FLAGS=-DOTA_TEST_CRASH pio run -e T-SIM7670G-S3-Standard
```

Copy `.pio/build/T-SIM7670G-S3-Standard/firmware.bin` somewhere safe, because the next normal build overwrites it.
Upload it with `scripts/upload_firmware.py --image <file>`, then target a board at it.

What should happen:

1. The board downloads the image, restarts, and logs "Trial boot of firmware …-crashtest" and "OTA_TEST_CRASH build - crashing on purpose".
2. It panics, and the bootloader goes back to the previous firmware.
3. The previous firmware logs "Firmware update: Rolled back from …-crashtest … - it crashed or reset before reaching the server (will try it once more)".
   It reports this to the device's update status, and uploads the core dump.
4. On a later sync it tries once more, crashes again, rolls back again, and reports "(failed 2 times - not trying it again)".
   After that it logs "Not updating to …" on each sync until the target is changed.

The crash only happens on a trial boot, so a copy of this build flashed over USB runs normally.
If rollback didn't work, the board would crash on every boot. Recover it by flashing over USB.
