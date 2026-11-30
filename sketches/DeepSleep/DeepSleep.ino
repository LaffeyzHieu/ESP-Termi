// Test nhiet: chip ngu sau (deep sleep, vai uA), cu 30 s day ~0.1 s de do nhiet roi ngu tiep.
// - Ngu ma board van nong  -> loi o linh kien khac tren duong 3.3V (vd LED RGB hu).
// - Ngu thi nhiet tut dan   -> chinh chip ESP32-S3 dang ri dong khi chay.
// Cong COM (chip CH343 rieng) khong mat khi ESP ngu; nap code moi van tu reset duoc qua RTS.
#include <esp_sleep.h>

RTC_DATA_ATTR int wakeCount = 0;   // bien nam trong RTC RAM, giu duoc qua deep sleep

void setup() {
  setCpuFrequencyMhz(80);
  rgbLedWrite(48, 0, 0, 0);        // LED RGB tren devkit: tat
  Serial.begin(115200);
  delay(30);
  wakeCount++;
  Serial.printf("DeepSleep #%d: temp=%.1fC, ngu 30s...\n", wakeCount, temperatureRead());
  Serial.flush();
  esp_sleep_enable_timer_wakeup(30ULL * 1000000ULL);
  esp_deep_sleep_start();
}

void loop() {}
