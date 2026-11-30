// LED ngoai o GPIO 4, 5, 6 (khong dung LED RGB GPIO48 tren devkit).
// Nhe nhat co the: tat WiFi + BT, CPU 80 MHz.
// Noi day: GPIO -> dien tro 220-330 ohm -> chan dai LED, chan ngan LED -> GND.
// Lenh serial: led on | led off | blink | 4 on | 5 off | 6 on ...
#include <WiFi.h>

const int PINS[] = {4, 5, 6};
const int N = 3;
bool state[N] = {false, false, false};
bool blinkMode = true;
int blinkIdx = 0;
unsigned long lastStep = 0, lastLog = 0;

void setPin(int i, bool on) {
  state[i] = on;
  digitalWrite(PINS[i], on ? HIGH : LOW);
}

void setAll(bool on) {
  for (int i = 0; i < N; i++) setPin(i, on);
}

void setup() {
  WiFi.mode(WIFI_OFF);
  btStop();
  setCpuFrequencyMhz(80);
  // LED RGB WS2812 tren devkit (GPIO48) nho mau cuoi cung qua reset -> chu dong tat no.
  rgbLedWrite(48, 0, 0, 0);
  for (int i = 0; i < N; i++) { pinMode(PINS[i], OUTPUT); setPin(i, false); }
  Serial.begin(115200);
  delay(200);
  Serial.println("Led456: GPIO 4,5,6 | RGB48 OFF | WiFi OFF | CPU 80 MHz");
}

void loop() {
  unsigned long now = millis();

  // Blink: chay vong 4 -> 5 -> 6, moi LED sang 300 ms.
  if (blinkMode && now - lastStep > 300) {
    lastStep = now;
    setAll(false);
    setPin(blinkIdx, true);
    blinkIdx = (blinkIdx + 1) % N;
  }

  if (now - lastLog > 1000) {
    lastLog = now;
    // temperatureRead(): cam bien nhiet ben trong chip ESP32-S3 (sai so vai do, du de theo doi xu huong).
    Serial.printf("[%lu] alive, temp=%.1fC, 4=%d 5=%d 6=%d %s\n", now, temperatureRead(), state[0], state[1], state[2], blinkMode ? "(blink)" : "");
  }

  if (Serial.available()) {
    String cmd = Serial.readStringUntil('\n');
    cmd.trim();
    if (cmd == "led on")       { blinkMode = false; setAll(true);  Serial.println("LED = ON"); }
    else if (cmd == "led off") { blinkMode = false; setAll(false); Serial.println("LED = OFF"); }
    else if (cmd == "blink")   { blinkMode = true;                 Serial.println("LED = BLINK"); }
    else {
      // "4 on", "5 off"...
      int sp = cmd.indexOf(' ');
      int pin = sp > 0 ? cmd.substring(0, sp).toInt() : -1;
      String act = sp > 0 ? cmd.substring(sp + 1) : "";
      int idx = -1;
      for (int i = 0; i < N; i++) if (PINS[i] == pin) idx = i;
      if (idx >= 0 && (act == "on" || act == "off")) {
        blinkMode = false;
        setPin(idx, act == "on");
        Serial.printf("GPIO%d = %s\n", pin, act == "on" ? "ON" : "OFF");
      } else if (cmd.length()) {
        Serial.println("? lenh la: " + cmd + "  (dung: led on|led off|blink|4 on|5 off...)");
      }
    }
  }
  delay(5);
}
