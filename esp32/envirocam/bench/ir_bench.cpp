// Bench test for the IR-cut filter + IR LED board - a serial menu, no camera, SD card or network.
// Build/flash with: pio run -e ir-bench -t upload -t monitor
// See "Bench test" in ir-driver-stripboard.md. Compiles to nothing in the normal firmware.
#ifdef IR_BENCH_TEST

#include <Arduino.h>
#include <Wire.h>
#include "../utilities.h"
#include "../ir_driver.h"

static const uint32_t LED_MAX_ON_MS = 30000;

static IrDriver ir;
static bool ledsLit = false;
static uint32_t ledsLitAtMs = 0;

static uint32_t batteryMv()
{
    return analogReadMilliVolts(BOARD_BAT_ADC_PIN) * 2;
}

static void scanBus()
{
    Serial.println("I2C scan (expect 0x20 = IR board, 0x28 = camera power chip):");
    for (uint8_t addr = 0x08; addr < 0x78; addr++) {
        Wire.beginTransmission(addr);
        if (Wire.endTransmission() == 0) {
            Serial.printf("  0x%02X%s\n", addr,
                          addr == IR_EXPANDER_ADDR ? "  IR board" : addr == 0x28 ? "  camera power chip" : "");
        }
    }
    Serial.println(ir.begin(Wire) ? "IR board ready, all outputs off" : "IR board NOT found or not responding properly");
    ledsLit = false;
}

static void ledsOff()
{
    ledsLit = false;
    Serial.println(ir.allOff() ? "All outputs off" : "FAILED to switch outputs off - unplug the battery");
}

static void moveFilter(IrFilter position)
{
    ledsLit = false;   // moveFilter() ends with everything off
    bool ok = ir.moveFilter(position);
    Serial.printf("Pulsed filter to %s (%s wiring): %s\n", position == IrFilter::Day ? "DAY" : "NIGHT",
                  ir.reversed() ? "reversed" : "normal", ok ? "ok" : "I2C FAILED");
}

static void ledsOn()
{
    uint32_t before = batteryMv();
    if (!ir.ledsOn()) {
        Serial.println("LEDs: I2C FAILED");
        return;
    }
    ledsLit = true;
    ledsLitAtMs = millis();
    delay(100);
    Serial.printf("LEDs on. Battery %u mV -> %u mV, fault: %s. Switches off by itself after %u s\n",
                  (unsigned)before, (unsigned)batteryMv(), ir.fault() ? "YES" : "no", (unsigned)(LED_MAX_ON_MS / 1000));
}

static void help()
{
    Serial.println("\n--- IR board bench test ---");
    Serial.println("  s  scan I2C and re-initialise the board");
    Serial.println("  d  filter to DAY (IR blocked)");
    Serial.println("  n  filter to NIGHT (IR passes)");
    Serial.println("  r  swap day/night coil direction (saved on this LilyGo)");
    Serial.println("  c  cycle the filter 10 times");
    Serial.println("  l  LEDs on");
    Serial.println("  o  everything off");
    Serial.println("  ?  this help\n");
}

void setup()
{
    Serial.begin(115200);
    Wire.begin(BOARD_SDA_PIN, BOARD_SCL_PIN);
    ir.begin(Wire);   // Off straight away, before waiting for the serial monitor
    delay(2000);
    help();
    scanBus();
}

void loop()
{
    if (ledsLit && millis() - ledsLitAtMs >= LED_MAX_ON_MS) {
        Serial.println("LED time limit");
        ledsOff();
    }
    if (!Serial.available()) {
        delay(10);
        return;
    }
    switch (Serial.read()) {
        case 's': scanBus(); break;
        case 'd': moveFilter(IrFilter::Day); break;
        case 'n': moveFilter(IrFilter::Night); break;
        case 'r':
            ir.setReversed(!ir.reversed());
            Serial.printf("Coil direction now %s (saved)\n", ir.reversed() ? "reversed" : "normal");
            break;
        case 'c':
            for (int i = 0; i < 10; i++) {
                moveFilter(i % 2 ? IrFilter::Day : IrFilter::Night);
                delay(700);
            }
            break;
        case 'l': ledsOn(); break;
        case 'o': ledsOff(); break;
        case '?': help(); break;
        default: break;   // newline etc.
    }
}

#endif   // IR_BENCH_TEST
