// Vi du sketch nhieu file: cau hinh o config.h, code LED o leds.h/leds.cpp.
// Lenh serial: led on | led off | blink | 4 on | 5 off ...
#include <WiFi.h>
#include "config.h"
#include "leds.h"

unsigned long lastLog = 0;

void setup() {
  WiFi.mode(WIFI_OFF);
  btStop();
  setCpuFrequencyMhz(80);
  rgbLedWrite(48, 0, 0, 0);   // LED RGB tren devkit: tat
  ledsBegin();
  Serial.begin(115200);
  delay(200);
  Serial.println(GREETING);
}

void loop() {
  ledsUpdate();

  if (millis() - lastLog >= LOG_MS) {
    lastLog = millis();
    Serial.printf("[%lu] alive, temp=%.1fC, blink=%dms, %s\n", millis(), temperatureRead(), BLINK_MS, ledsState().c_str());
  }

  if (Serial.available()) {
    String cmd = Serial.readStringUntil('\n');
    cmd.trim();
    if (cmd == "led on")       { ledsAll(true);  Serial.println("LED = ON"); }
    else if (cmd == "led off") { ledsAll(false); Serial.println("LED = OFF"); }
    else if (cmd == "blink")   { ledsBlink();    Serial.println("LED = BLINK"); }
    else {
      int sp = cmd.indexOf(' ');
      String act = sp > 0 ? cmd.substring(sp + 1) : "";
      if (sp > 0 && (act == "on" || act == "off") && ledsSetPin(cmd.substring(0, sp).toInt(), act == "on"))
        Serial.printf("GPIO%s = %s\n", cmd.substring(0, sp).c_str(), act == "on" ? "ON" : "OFF");
      else if (cmd.length())
        Serial.println("? lenh la: " + cmd);
    }
  }
  delay(5);
}
