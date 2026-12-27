// Exposure maths for LED-lit photos - see meterIrExposure() in main.cpp. Kept free of Arduino and
// sensor code so it can be tested on a PC.
#pragma once

#include <algorithm>
#include <cmath>

#define IR_TARGET_BRIGHTNESS   55     // sensor average, 0-255 - what its own auto exposure aims for by day
#define IR_BRIGHTNESS_OK_MIN   42
#define IR_BRIGHTNESS_OK_MAX   75
#define IR_BLACK_LEVEL         4      // what the average reads in the dark
#define IR_LOW_NOISE_GAIN      8.0f   // gain is preferred to a longer frame up to here, a longer frame beyond
#define IR_MIN_EXPOSURE_LINES  16

struct IrExposure {
    int lines;        // exposure time, in sensor lines
    float gain;
};

// Splits an amount of light (exposure lines x gain) into the two. In order of preference: a longer
// exposure within the normal frame; gain up to IR_LOW_NOISE_GAIN; a stretched frame (more blur, and
// the LEDs on for longer); then the rest of the gain (noise).
inline IrExposure splitIrLight(float light, int normalLines, int maxLines, float maxGain)
{
    float lowGain = std::min(IR_LOW_NOISE_GAIN, maxGain);
    float lines = std::min(light, (float)normalLines);
    float gain = std::min(std::max(light / lines, 1.0f), lowGain);
    lines = std::min(std::max(light / gain, (float)IR_MIN_EXPOSURE_LINES), (float)std::max(maxLines, normalLines));
    gain = std::min(std::max(light / lines, 1.0f), maxGain);
    return {(int)lines, gain};
}

inline bool irBrightnessOk(int brightness)
{
    return brightness >= IR_BRIGHTNESS_OK_MIN && brightness <= IR_BRIGHTNESS_OK_MAX;
}

// The next amount of light to try, given the brightness the last one produced. Steps are limited to
// 16x either way: near black or white the reading says which way to go, but not how far. The 1.25
// power is because brightness changes by less than the light does (the sensor's tone curve), which
// would otherwise make every step fall short.
inline float nextIrLight(float light, int brightness)
{
    if (brightness >= 250) {
        return light / 16;
    }
    float ratio = (float)(IR_TARGET_BRIGHTNESS - IR_BLACK_LEVEL) / std::max(brightness - IR_BLACK_LEVEL, 1);
    return light * std::min(std::max(std::pow(ratio, 1.25f), 1 / 16.0f), 16.0f);
}
