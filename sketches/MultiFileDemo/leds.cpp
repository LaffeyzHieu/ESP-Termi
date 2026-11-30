#include "leds.h"
#include "config.h"

static bool state[LED_COUNT];
static bool blinkMode = true;
static int blinkIdx = 0;
static unsigned long lastStep = 0;

static void setIdx(int i, bool on) {
  state[i] = on;
  digitalWrite(LED_PINS[i], on ? HIGH : LOW);
}

void ledsBegin() {
  for (int i = 0; i < LED_COUNT; i++) { pinMode(LED_PINS[i], OUTPUT); setIdx(i, false); }
}

void ledsUpdate() {
  if (!blinkMode || millis() - lastStep < BLINK_MS) return;
  lastStep = millis();
  for (int i = 0; i < LED_COUNT; i++) setIdx(i, i == blinkIdx);
  blinkIdx = (blinkIdx + 1) % LED_COUNT;
}

void ledsAll(bool on) {
  blinkMode = false;
  for (int i = 0; i < LED_COUNT; i++) setIdx(i, on);
}

void ledsBlink() { blinkMode = true; }

bool ledsSetPin(int gpio, bool on) {
  for (int i = 0; i < LED_COUNT; i++)
    if (LED_PINS[i] == gpio) { blinkMode = false; setIdx(i, on); return true; }
  return false;
}

String ledsState() {
  String s;
  for (int i = 0; i < LED_COUNT; i++) s += String(LED_PINS[i]) + "=" + (state[i] ? "1 " : "0 ");
  if (blinkMode) s += "(blink)";
  return s;
}
