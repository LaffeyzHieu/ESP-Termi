// Vi du can thu vien ngoai: TinyGPSPlus (doc toa do tu module GPS qua Serial1).
// Chua cai thu vien -> bam "Kiem tra" tren dien thoai se thay goi y "Cai TinyGPSPlus".
#include <TinyGPSPlus.h>

TinyGPSPlus gps;

void setup() {
  Serial.begin(115200);
  Serial1.begin(9600, SERIAL_8N1, 18, 17);   // RX=18, TX=17 noi voi module GPS
}

void loop() {
  while (Serial1.available()) gps.encode(Serial1.read());
  static unsigned long last = 0;
  if (millis() - last > 2000) {
    last = millis();
    if (gps.location.isValid())
      Serial.printf("lat=%.6f lng=%.6f sats=%d\n", gps.location.lat(), gps.location.lng(), gps.satellites.value());
    else
      Serial.printf("cho GPS... (%lu ky tu da doc)\n", gps.charsProcessed());
  }
}
