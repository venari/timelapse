# IR-cut and IR LED driver board

*Envirocam night kit · stripboard rev A*

One Qwiic connection to the LilyGo T-SIM7670G-S3 drives the IR-cut filter coil and a string of IR LEDs. An MCP23008 expander, socketed, drives an Adafruit DRV8833 breakout. The main board is 28 × 12 holes at 0.1″ pitch with the copper strips running horizontally. The LEDs mount on a separate small board at the enclosure window.

Columns are numbered 1–28 and rows lettered A–L, so a hole is named like `D25`.

The board drawings are SVG files in the `ir-driver-stripboard-images` folder next to this file; keep the two together. Each drawing is followed by a text-grid version for viewers that can't show images.

## Main board: component side

![Main board, component side](ir-driver-stripboard-images/ir-driver-main-component.svg)

The same layout as a text grid:

```
      1  2  3  4  5  6  7  8  9 10 11 12 13 14 15 16 17 18 19 20 21 22 23 24 25 26 27 28
 A    q  -  -  -  -  r  -  -  -  -  L  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -   A
 B    q  -  L  -  -  -  -  -  -  -  -  c  -  L  -  -  -  -  -  -  -  -  -  -  -  -  -  -   B
 C    q  -  -  -  -  -  u  X  -  u  L  c  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -   C
 D    q  -  -  -  -  -  u  X  -  u  -  -  X  -  d  -  -  -  -  -  -  -  +  f  X  f  -  j   D
 E    -  -  L  L  -  -  u  X  -  u  -  -  X  L  d  -  -  -  -  o  -  -  e  -  -  -  -  j   E
 F    -  -  -  L  L  -  u  X  -  u  -  -  -  -  d  -  X  -  -  o  -  -  -  -  -  -  -  -   F
 G    -  -  L  -  L  -  u  X  -  u  -  -  -  -  d  -  X  -  -  d  -  -  -  -  -  -  -  j   G
 H    -  -  -  -  -  r  u  X  -  u  -  -  -  -  d  -  X  -  -  d  -  -  -  -  -  -  -  j   H
 I    -  -  -  -  -  -  u  X  -  u  -  -  -  -  d  -  X  -  -  d  -  -  -  -  -  -  -  j   I
 J    -  -  -  -  -  -  u  X  -  u  -  -  -  -  d  -  X  -  -  d  -  -  -  -  -  -  -  j   J
 K    -  -  L  -  -  -  u  X  -  u  -  -  -  -  d  -  X  -  -  -  -  -  -  -  -  -  -  -   K
 L    -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -   L
```

| Mark | Meaning |
|---|---|
| `-` | Copper strip, unused hole |
| `X` | Track cut |
| `L` | Wire link end (see the links table) |
| `q` | J1 Qwiic pigtail |
| `r` | R1 10 kΩ |
| `u` | U1 MCP23008 socket pins |
| `c` | C1 100 nF |
| `d` | U2 DRV8833 breakout header pins |
| `o` | Breakout pad with no header pin fitted (BS at E20, AS at F20) |
| `+` / `e` | C2 220 µF, + at D23, − at E23 |
| `f` | F1 PTC fuse |
| `j` | J2 / J4 / J3 2-pin connectors |

## Main board: copper side (mirrored)

Seen from underneath with the board flipped left to right, so column 1 is on the right. Use this view to mark the track cuts.

![Main board, copper side (mirrored)](ir-driver-stripboard-images/ir-driver-main-copper.svg)

As a text grid (`o` is a solder joint, `X` a cut):

```
     28 27 26 25 24 23 22 21 20 19 18 17 16 15 14 13 12 11 10  9  8  7  6  5  4  3  2  1
 A    -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  o  -  -  -  -  o  -  -  -  -  o   A
 B    -  -  -  -  -  -  -  -  -  -  -  -  -  -  o  -  o  -  -  -  -  -  -  -  -  o  -  o   B
 C    -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  o  o  o  -  X  o  -  -  -  -  -  o   C
 D    o  -  o  X  o  o  -  -  -  -  -  -  -  o  -  X  -  -  o  -  X  o  -  -  -  -  -  o   D
 E    o  -  -  -  -  o  -  -  -  -  -  -  -  o  o  X  -  -  o  -  X  o  -  -  o  o  -  -   E
 F    -  -  -  -  -  -  -  -  -  -  -  X  -  o  -  -  -  -  o  -  X  o  -  o  o  -  -  -   F
 G    o  -  -  -  -  -  -  -  o  -  -  X  -  o  -  -  -  -  o  -  X  o  -  o  -  o  -  -   G
 H    o  -  -  -  -  -  -  -  o  -  -  X  -  o  -  -  -  -  o  -  X  o  o  -  -  -  -  -   H
 I    o  -  -  -  -  -  -  -  o  -  -  X  -  o  -  -  -  -  o  -  X  o  -  -  -  -  -  -   I
 J    o  -  -  -  -  -  -  -  o  -  -  X  -  o  -  -  -  -  o  -  X  o  -  -  -  -  -  -   J
 K    -  -  -  -  -  -  -  -  -  -  -  X  -  o  -  -  -  -  o  -  X  o  -  -  -  o  -  -   K
 L    -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -  -   L
```

## LED board

Drawn for 10 LEDs; for 5, cut the board after column 16. Each LED has its own 120 Ω resistor. The middle strip is cut between LEDs so every resistor feeds only its own LED. Fit each LED with its flat side (cathode, short lead) towards row C.

![LED board, component side](ir-driver-stripboard-images/ir-driver-led-component.svg)

Component side as a text grid (`w` input wire, `r` resistor, `a` LED anode, `k` LED cathode, `X` cut):

```
      1  2  3  4  5  6  7  8  9 10 11 12 13 14 15 16 17 18 19 20 21 22 23 24 25 26 27 28 29 30 31
 A    w  r  -  -  r  -  -  r  -  -  r  -  -  r  -  -  r  -  -  r  -  -  r  -  -  r  -  -  r  -  -   A
 B    -  r  a  X  r  a  X  r  a  X  r  a  X  r  a  X  r  a  X  r  a  X  r  a  X  r  a  X  r  a  -   B
 C    w  -  k  -  -  k  -  -  k  -  -  k  -  -  k  -  -  k  -  -  k  -  -  k  -  -  k  -  -  k  -   C
```

![LED board, copper side (mirrored)](ir-driver-stripboard-images/ir-driver-led-copper.svg)

Copper side (mirrored) as a text grid:

```
     31 30 29 28 27 26 25 24 23 22 21 20 19 18 17 16 15 14 13 12 11 10  9  8  7  6  5  4  3  2  1
 A    -  -  o  -  -  o  -  -  o  -  -  o  -  -  o  -  -  o  -  -  o  -  -  o  -  -  o  -  -  o  o   A
 B    -  o  o  X  o  o  X  o  o  X  o  o  X  o  o  X  o  o  X  o  o  X  o  o  X  o  o  X  o  o  -   B
 C    -  o  -  -  o  -  -  o  -  -  o  -  -  o  -  -  o  -  -  o  -  -  o  -  -  o  -  -  o  -  o   C
```

Row A takes LED + from J4, row C takes LED − from J4.

## Build order

1. Cut the main board to 28 × 12 holes, then mark hole A1 on **both** sides with a pen. Use the copper-side grid when cutting tracks; from underneath, everything is mirrored left to right.
2. Make the 18 track cuts and check each one with a meter or a magnifier. A sliver of copper left in a cut is the most common stripboard fault.
3. Fit the 6 wire links. Link B14–E14 sits under the edge of the DRV8833 breakout, so it has to go in before the breakout's header.
4. Fit R1 and C1, then the DIP-18 socket with its notch towards row C. Leave the chip out for now.
5. Fit the female headers for the DRV8833: 8 pins in column 15 (D–K) and 4 pins in column 20 (G–J). On the breakout, solder only those 8 + 4 male pins and leave the AS/BS pair off.
6. Fit C2, F1 and the three 2-pin connectors J2, J3, J4.
7. Run the meter checks below **before** inserting the MCP23008 or the breakout.
8. Insert both modules, plug in Qwiic, and run an I2C scan on the LilyGo. You should see `0x20` (MCP23008) next to the existing `0x28` (camera power chip).

## Track cuts (18)

| Where | Why |
|---|---|
| C8 – K8 | Under the MCP23008 (9 cuts): separates its left and right pin rows |
| D13, E13 | Keeps battery voltage (VM) and the breakout's GND off GP7 and GP6 |
| F17 – K17 | Under the breakout (6 cuts): separates inputs from outputs and isolates the unused sense pad |
| D25 | Battery side of the fuse |

## Wire links (6)

| From – to | Joins |
|---|---|
| B3 – E3 | GND to A2 |
| E4 – F4 | A2 to A1 |
| F5 – G5 | A1 to A0 (address 0x20) |
| G3 – K3 | A0 to VSS |
| A11 – C11 | 3.3 V to VDD |
| B14 – E14 | GND to the breakout's GND |

## Placement

| Part | Holes | Notes |
|---|---|---|
| J1 Qwiic pigtail | A1 B1 C1 D1 | 3V3 red · GND black · SCL yellow · SDA blue. Solder the wires straight in or use a 4-pin header. |
| R1 10 kΩ | A6 – H6 | RESET pull-up. Stand it upright or lay it along column 6. |
| U1 MCP23008 (DIP-18 socket) | pin 1 at C7 | Pins 1–9 run down column 7 (C–K), pins 18–10 down column 10. Notch towards row C. |
| C1 100 nF | B12 – C12 | Decoupling capacitor, VDD to GND, right next to pin 18. |
| U2 DRV8833 breakout | col 15 D–K · col 20 G–J | The 8-pin side faces the MCP23008 with VM at the top (row D). The breakout's own screw terminal is not used. |
| C2 220 µF 16 V | D23 (+) · E23 (−) | Electrolytic: watch the polarity. |
| F1 PTC fuse (RXEF050) | D24 – D26 | Bridges the D25 cut. |
| J2 VBAT in | D28 (+) · E28 (−) | Use a polarised plug such as JST-XH. The VM pin bypasses the breakout's reverse-polarity protection. |
| J4 LEDs | G28 (+) · H28 (−) | To the LED board: + to row A, − to row C. |
| J3 IR-cut coil | I28 · J28 | Either way round. Set the direction in firmware after a bench test. |

### Pin-by-pin, rows D–K

| Row | MCP23008 right pin (col 10) | Breakout left pin (col 15) | Breakout right pin (col 20) | Edge connector (col 28) |
|---|---|---|---|---|
| C | VDD (pin 18) | – | – | – |
| D | GP7 (cut at D13) | VM | – | J2 + (via F1) |
| E | GP6 (cut at E13) | GND | BS (no pin) | J2 − |
| F | GP5 → FLT | FLT | AS (no pin) | – |
| G | GP4 → BIN1 | BIN1 | BOUT1 | J4 + (LEDs) |
| H | GP3 → BIN2 | BIN2 | BOUT2 | J4 − (LEDs) |
| I | GP2 → SLP | SLP | AOUT2 | J3 (coil) |
| J | GP1 → AIN2 | AIN2 | AOUT1 | J3 (coil) |
| K | GP0 → AIN1 | AIN1 | – | – |

## Firmware pin map (MCP23008 at 0x20)

| Pin | Drives | Use |
|---|---|---|
| GP0 | AIN1 | Coil direction 1 |
| GP1 | AIN2 | Coil direction 2 |
| GP2 | SLP | High = bridge on |
| GP3 | BIN2 | LEDs: hold low |
| GP4 | BIN1 | LEDs: high = on |
| GP5 | FLT | Input with the internal pull-up on; reads low on a fault |
| GP6, GP7 | (none) | Leave as inputs |

The pins are not assigned in order on purpose: this mapping lets the expander's GP pins sit on the same strips as the DRV8833 inputs, so no wires are needed between the two chips.

## Meter checks before inserting chips

| Between | Expect |
|---|---|
| A1 – B1 | Open (3V3 not shorted to GND) |
| D15 – D10 | Open (battery kept off GP7) |
| E15 – B1 | Short (breakout GND) |
| E7, F7, G7, K7 – B1 | Short (A2, A1, A0, VSS) |
| H7 – A1 | About 10 kΩ |
| C7 – C10 … K7 – K10 | Open on every row |
| G15 – G20 … J15 – J20 | Open on every row |
| D28 – D15 | A few ohms or less, through F1 |

## Connecting to the LilyGo

### Which Qwiic socket

The LilyGo has two sockets that look the same. Use the **I2C** one.

| Socket | Pins | Use for this board? |
|---|---|---|
| I2C | SDA = GPIO 3, SCL = GPIO 2 | Yes. The firmware uses these pins, shared with the camera power chip. |
| UART | TX = GPIO 43, RX = GPIO 44 | No. The firmware doesn't look here, and the socket has no I2C pull-ups. |

If the labels aren't clear, plug into one socket with J2 disconnected and run the bench test scan. `0x28` is on the LilyGo itself, so it always shows; `0x20` only shows when this board is in the I2C socket. Power off before swapping sockets. Before the first plug-in, check with a meter that the socket's 3.3 V and GND line up with the lead's red and black wires.

Pins are from LilyGo's `QWIIC_I2C_Scan` and `QWIIC_UART_loopback` examples for the Standard series.

### Power

The board needs two supplies:

| Supply | Connects at | Powers |
|---|---|---|
| 3.3 V | J1 (Qwiic) | MCP23008 only |
| VBAT | J2, through F1 | DRV8833 VM: the coil and LEDs |

- **Don't run the coil and LEDs from 3.3 V.** Ten LEDs at 82 Ω draw about 230–340 mA, and that rail also feeds the ESP32.
- **Don't run the MCP23008 from VBAT.** On a full 4.2 V battery it needs about 3.4 V to read a high, and the I2C lines are at 3.3 V.
- **Check J2's polarity with a meter before plugging in.** VM has no reverse-polarity protection.
- **Take VBAT from the battery**, or from a LilyGo pin measured as raw battery voltage. Don't use the solar or USB 5 V input.
- **Keep the J2 lead short.** F1 is on this board, so it doesn't protect the lead.
- **Fit the battery for coil and LED tests.** With USB alone the scan works, but VBAT may not be powered.
- VBAT can stay connected: the firmware puts the DRV8833 to sleep between photos. Confirm the sleep current with a meter on the J2 lead.

## Bench test

`bench/ir_bench.cpp` is a serial menu that drives this board on its own, with no camera, SD card or network needed. Do the meter checks first.

1. With J2 (battery), the coil and the LEDs unplugged, connect Qwiic only (the I2C socket, see above) and run `pio run -e ir-bench -t upload -t monitor`. The scan should list `0x20` and `0x28`.
2. Power off, connect J2 and the coil, and start again. Press `n` then `d`: the filter should click across and back. Look through the lens mount: the **day** position has the tinted or reflective filter in front of the sensor. If they're the wrong way round, press `r`. That's saved in the LilyGo's flash, and the normal firmware uses it too.
3. Press `c` to cycle the filter 10 times. It should move every time, and the coil should stay cool.
4. Power off, connect the LED board and start again. Press `l`. Expect `fault: no` and only a small battery drop. Measure across a few of the LED resistors: 1.6–2.8 V across 82 Ω means 20–34 mA. The LEDs switch off after 30 s, or with `o`. A phone's front camera usually shows them glowing.
5. Press `l`, then press the LilyGo's reset button. The LEDs should go out as it restarts.
6. Flash the normal firmware again: `pio run -e T-SIM7670G-S3-Standard -t upload`.

Don't look into the lit LEDs up close: the light is strong even though it's nearly or completely invisible.

## In the normal firmware

- The board is detected on every boot; units without one behave as before.
- The website's camera edit page has the infrared mode and filter direction, and shows what the board last reported. The setup hotspot page has a 30 s IR test for aiming the LEDs, a button to swap the filter direction, and the mode. The website's values win at the next sync. With the direction on Auto, the board's own setting is used.
- `irMode` (also in the SD card's `config.json`): `auto` (default) uses IR once the sun is 6° below the horizon, `off` never does, and `night` always does, for testing in daylight.
- Each lit photo is metered: the camera adjusts exposure and gain with the LEDs on until the brightness is right, and logs a line starting `IR metering`. `(too dark)` means it reached its limits, so the scene needs more LEDs or a closer subject.
- `irExposureMultiplier` (1–4, default 3) is the longest exposure metering may use. Lower it if moving things blur too much.
- `irMaxGain` (1–64, default 64) is the highest gain metering may use. Lower it if dark scenes are too noisy.
- The first lit photo after a reset runs a 10 s check first and logs a line starting `IR check`: the brightness with the LEDs off and on, for each filter position. The LEDs should add clearly more in the night position. If they clearly add more in the day position, the filter is back to front: the firmware swaps the coil direction itself, measures again to confirm, and saves it. It can only do this at night, so check daytime colours after an install. If they add hardly anything in either, something else is blocking IR, such as a coating on the lens.
- The LEDs are lit only while a photo is being taken. IR photos are greyscale unless `irColour` is on (also on the website and setup page); the colours are false, usually pink or purple.
- LED brightness is fixed at full. The MCP23008 has no PWM, so dimming would need a wire from a spare ESP32 pin to BIN1, with GP4 made an input.
- The log records the board being found, each filter move, how long the LEDs were on, and any driver fault.

## Before you solder

> **Check the breakout's pin order.** It was taken from Adafruit's published Eagle board file: VM, GND, FLT, BIN1, BIN2, SLP, AIN2, AIN1 down one side; BOUT1, BOUT2, AOUT2, AOUT1 on the other. Adafruit updated the silkscreen in December 2022 and says the electrical function did not change. Hold your breakout against this layout anyway and confirm the labels before soldering the header.

- **Order of operations in firmware:** SLP high → AIN1/AIN2 pulse for 250–300 ms → both low → SLP low. For the LEDs: SLP high, BIN1 high, BIN2 low, and only while the camera is exposing.
- **Reset behaviour:** an ESP32 reset does not reset the MCP23008, so write all outputs low early in boot, after `Wire.begin()` in `setCameraPower()`.
- **Changes from the earlier parts list:** no MOSFET, as the second H-bridge switches the LEDs. No 100k pull-downs: SLP has a pull-down on the breakout, which keeps both bridges off at power-up and through deep sleep whatever the inputs do. The terminals are 2.54 mm pitch to fit the stripboard, for example JST-XH.
- **Shared I2C bus:** this board sits on the same Qwiic bus as the camera power chip. Keep the pigtail short and well sealed.
- **LED resistors:** 120 Ω keeps each LED near 20 mA across the battery range. For the Jaycar ZD1945 (Kingbright L-53F3C/BT, 50 mA continuous max), 82 Ω or 68 Ω gives more light while staying under the limit; with 68 Ω on 10 LEDs, use a 0.75 A fuse.

## Parts list

Quantities are for **two boards** (two cameras) with a few spares on the cheap parts. `ir-driver-bom.csv` next to this file has the same list for uploading to the DigiKey, Mouser or element14 BOM tools (they ship to NZ). Check stock and suffixes before ordering.

| Ref | Part | MPN | Qty | Notes |
|---|---|---|---|---|
| U2 | Adafruit DRV8833 breakout | Adafruit 3297 | 2 | Comes with a male header strip |
| U1 | MCP23008 I2C expander, DIP-18 | MCP23008-E/P | 3 | 1 spare |
| – | DIP-18 IC socket, 0.3″ | any | 2 | |
| J1 | Qwiic/STEMMA QT to male header cable, 150 mm | Adafruit 4209 | 2 | Red 3V3, black GND, blue SDA, yellow SCL |
| F1 | PTC fuse, 0.5 A hold, 5.05 mm leads | Littelfuse RXEF050 | 3 | Not the -2 suffix (tape and reel) |
| C2 | 220 µF 16 V electrolytic, 6.3 × 11 mm, **2.5 mm pitch** | Nichicon UVK1C221MED | 3 | Replaces the obsolete UVR1C221MED; any 2.5 mm pitch part fits |
| C1 | 100 nF 50 V ceramic, 2.54 mm pitch | KEMET C320C104K5R5TA | 5 | |
| R1 | 10 kΩ ¼ W | Yageo MFR-25FBF52-10K | 10 | |
| LED board | 82 Ω ¼ W, one per LED | Yageo MFR-25FBF52-82R | 25 | ~23–34 mA per LED across the battery range, inside the 50 mA rating |
| LED board | IR LED, 5 mm | Kingbright WP7113SF7C (850 nm, 20°) **or** Jaycar ZD1945 (940 nm, 30°) | 25 | 10 per camera + spares; see the choice below |
| U2 socket | 1×8 female header, 2.54 mm | Sullins PPTC081LFBN-RC | 2 | |
| U2 socket | 1×4 female header, 2.54 mm | Sullins PPTC041LFBN-RC | 2 | |
| J2 | JST-XH 2-pin header, polarised | JST B2B-XH-A(LF)(SN) | 3 | Plus a pre-crimped JST-XH 2-pin pigtail per board, so no crimp tool is needed |

Local (Jaycar or similar):

- Stripboard, 0.1″: enough for 28 × 12 and 31 × 3 holes per camera.
- Tinned copper wire (about 0.6 mm) for the links.
- Hookup wire for the LED and coil leads. J3 and J4 are soldered straight to the board in this list, rather than using connectors.
- A stripboard track cutter, or a 3.5 mm drill bit turned by hand.

**LED choice:**
- **WP7113SF7C:** 850 nm, where the OV5640 is more sensitive. It has a faint red glow and a narrow 20° beam.
- **ZD1945:** 940 nm with no visible glow, but darker images. It's at Jaycar locally with a 30° beam.
- Either way, 82 Ω suits both. Neither covers the full 110° view, so angle some LEDs outwards.

**Changes from the layout above:**
- **LED resistors:** 82 Ω instead of 120 Ω.
- **J3 and J4:** wires are soldered directly instead of fitting connectors, because 2.54 mm screw terminals such as Phoenix MPT have an extra locating pin that doesn't suit stripboard.
- **C2:** must be the 2.5 mm pitch version, because the layout puts its legs one hole apart (D23/E23).
