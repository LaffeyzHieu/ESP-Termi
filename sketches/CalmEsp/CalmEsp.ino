// Sketch "ha nhiet": tat WiFi + Bluetooth, ha CPU xuong 80 MHz, chi in log nhe.
#include <WiFi.h>

void setup() {
  WiFi.mode(WIFI_OFF);        // tat han radio WiFi (AP cu se khong con)
  btStop();                   // tat Bluetooth
  setCpuFrequencyMhz(80);     // 240 -> 80 MHz cho mat
  Serial.begin(115200);
  delay(200);
  Serial.println("CalmEsp: WiFi OFF, BT OFF, CPU 80 MHz");
}

void loop() {
  Serial.printf("[%lu] calm\n", millis());
  delay(2000);                // ngu gan nhu suot, khong lam gi nang
}
