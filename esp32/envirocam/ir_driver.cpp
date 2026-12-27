#include "ir_driver.h"
#include <Preferences.h>

// MCP23008 registers
static const uint8_t REG_IODIR = 0x00;
static const uint8_t REG_GPPU  = 0x06;
static const uint8_t REG_GPIO  = 0x09;
static const uint8_t REG_OLAT  = 0x0A;

// Expander pins (firmware pin map in ir-driver-stripboard.md)
static const uint8_t PIN_AIN1 = 1 << 0;   // coil
static const uint8_t PIN_AIN2 = 1 << 1;   // coil
static const uint8_t PIN_SLP  = 1 << 2;   // high = bridge awake
static const uint8_t PIN_BIN1 = 1 << 4;   // LEDs (BIN2, GP3, stays low)
static const uint8_t PIN_FLT  = 1 << 5;   // input, low = fault

static const uint8_t DIR_MASK    = 0xE0;  // GP0-4 outputs, GP5-7 inputs
static const uint8_t PULLUP_MASK = 0xE0;  // FLT is open-drain; GP6/7 are unconnected, so don't let them float

static const char *PREFS_NAMESPACE = "irdriver";
static const char *PREFS_REVERSED  = "reversed";

bool IrDriver::write(uint8_t reg, uint8_t value)
{
    if (!_wire) {
        return false;
    }
    _wire->beginTransmission(IR_EXPANDER_ADDR);
    _wire->write(reg);
    _wire->write(value);
    return _wire->endTransmission() == 0;
}

bool IrDriver::read(uint8_t reg, uint8_t &value)
{
    if (!_wire) {
        return false;
    }
    _wire->beginTransmission(IR_EXPANDER_ADDR);
    _wire->write(reg);
    if (_wire->endTransmission() != 0 || _wire->requestFrom((uint8_t)IR_EXPANDER_ADDR, (uint8_t)1) != 1) {
        return false;
    }
    value = _wire->read();
    return true;
}

bool IrDriver::begin(TwoWire &wire)
{
    _wire = &wire;
    // Latches low before the pins become outputs, so nothing twitches on a fresh power-up.
    uint8_t direction = 0;
    if (!write(REG_OLAT, 0) || !write(REG_IODIR, DIR_MASK) || !write(REG_GPPU, PULLUP_MASK)
        || !read(REG_IODIR, direction) || direction != DIR_MASK) {
        _wire = nullptr;
        return false;
    }

    Preferences prefs;
    if (prefs.begin(PREFS_NAMESPACE, true)) {   // fails harmlessly until setReversed() first creates it
        _reversed = prefs.getBool(PREFS_REVERSED, false);
        prefs.end();
    }
    return true;
}

bool IrDriver::setReversed(bool reversed)
{
    _reversed = reversed;
    Preferences prefs;
    if (!prefs.begin(PREFS_NAMESPACE, false)) {
        return false;
    }
    bool saved = prefs.putBool(PREFS_REVERSED, reversed) > 0;
    prefs.end();
    return saved;
}

bool IrDriver::moveFilter(IrFilter position)
{
    if (!present() || position == IrFilter::Unknown) {
        return false;
    }
    uint8_t coilPin = ((position == IrFilter::Day) != _reversed) ? PIN_AIN1 : PIN_AIN2;
    bool ok = setOutputs(PIN_SLP);
    delay(2);   // DRV8833 needs 1 ms to wake
    ok = ok && setOutputs(PIN_SLP | coilPin);
    if (ok) {
        delay(IR_COIL_PULSE_MS);
    }
    // Always attempted, even after an error - a coil left driven overheats.
    return allOff() && ok;
}

bool IrDriver::ledsOn()
{
    if (!setOutputs(PIN_SLP)) {
        return false;
    }
    delay(2);
    if (!setOutputs(PIN_SLP | PIN_BIN1)) {
        allOff();
        return false;
    }
    return true;
}

bool IrDriver::allOff()
{
    if (!present()) {
        return false;
    }
    for (int attempt = 0; attempt < 3; attempt++) {
        if (setOutputs(0)) {
            return true;
        }
        delay(5);
    }
    return false;
}

bool IrDriver::fault()
{
    uint8_t pins = 0;
    return !read(REG_GPIO, pins) || !(pins & PIN_FLT);
}
