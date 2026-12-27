// Driver for the IR-cut filter + IR LED board (MCP23008 expander at 0x20 driving a DRV8833) -
// see ir-driver-stripboard.md. Shared by the envirocam firmware and bench/ir_bench.cpp.
#pragma once

#include <Arduino.h>
#include <Wire.h>

#define IR_EXPANDER_ADDR   0x20
#define IR_COIL_PULSE_MS   300    // The filter latches magnetically - the coil must never be left driven

enum class IrFilter : uint8_t {
    Unknown = 0,
    Day = 1,      // IR-cut filter in front of the sensor - normal colours
    Night = 2     // Filter out of the way - the sensor sees the IR LEDs
};

class IrDriver {
public:
    // Finds the board and switches everything off. The expander keeps its outputs through an ESP32
    // reset and deep sleep, so this must run as early as possible on every boot. False (and every
    // other call becomes a no-op returning false) if no board is fitted.
    bool begin(TwoWire &wire);
    bool present() const { return _wire != nullptr; }

    // Pulses the coil one way or the other. Which way is "day" depends on how the coil is wired -
    // see setReversed().
    bool moveFilter(IrFilter position);

    bool ledsOn();
    bool allOff();

    // DRV8833 FLT pin: over-current, over-temperature or under-voltage. Only meaningful while the
    // bridge is awake (i.e. LEDs on). Also true if the expander can't be read.
    bool fault();

    // Coil direction, kept in NVS because it belongs to this unit's wiring: survives reflashing
    // and SD card swaps, but not a full flash erase. Set with the bench test, or by the
    // firmware itself when it measures the filter to be back to front (checkIrLightPath() in main.cpp).
    // False if it couldn't be saved - it still applies until the next boot.
    bool reversed() const { return _reversed; }
    bool setReversed(bool reversed);

private:
    bool write(uint8_t reg, uint8_t value);
    bool read(uint8_t reg, uint8_t &value);
    bool setOutputs(uint8_t value) { return write(0x0A, value); }   // OLAT

    TwoWire *_wire = nullptr;
    bool _reversed = false;
};
