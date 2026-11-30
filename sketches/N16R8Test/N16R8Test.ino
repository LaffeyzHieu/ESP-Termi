// Tu kiem tra board ESP32-S3 N16R8 (16MB flash, 8MB PSRAM OPI).
// Build voi: FlashSize=16M, PSRAM=opi, PartitionScheme=app3M_fat9M_16MB
// FQBN: esp32:esp32:esp32s3:FlashSize=16M,PSRAM=opi,PartitionScheme=app3M_fat9M_16MB
// Ket qua in lai moi 5 s trong 1 phut (de khong lo khi mo Serial cham), roi ngu sau.
#include <WiFi.h>
#include <esp_flash.h>
#include <esp_partition.h>
#include <esp_chip_info.h>
#include <esp_sleep.h>

String report;
int passCount = 0, failCount = 0;

void result(const char* name, bool ok, const String& detail) {
  if (ok) passCount++; else failCount++;
  report += String(ok ? "PASS  " : "FAIL  ") + name + "  " + detail + "\n";
}

static uint32_t rng;
static inline uint32_t xs() { rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5; return rng; }

void testInfo() {
  esp_chip_info_t ci;
  esp_chip_info(&ci);
  uint64_t mac = ESP.getEfuseMac();   // doc tu eFuse: dung ca khi WiFi dang tat
  char macs[18];
  snprintf(macs, sizeof macs, "%02x:%02x:%02x:%02x:%02x:%02x", (uint8_t)mac, (uint8_t)(mac >> 8), (uint8_t)(mac >> 16),
           (uint8_t)(mac >> 24), (uint8_t)(mac >> 32), (uint8_t)(mac >> 40));
  report += String("Chip: ") + ESP.getChipModel() + " rev " + ESP.getChipRevision() + ", " + ci.cores + " nhan, "
          + ESP.getCpuFreqMHz() + " MHz, MAC " + macs + "\n";
}

void testPsram() {
  bool found = psramFound();
  size_t size = ESP.getPsramSize();
  result("PSRAM nhan duoc", found, String(size / 1024) + " KB");
  result("PSRAM du 8MB", size >= 7u * 1024 * 1024, String(size / 1024.0 / 1024.0, 2) + " MB (can ~8 MB)");
  if (!found) return;

  // Cap phat tung khoi 512KB toi khi het PSRAM, ghi so ngau nhien roi doc lai so sanh.
  const size_t BLK = 512 * 1024;
  uint32_t* blocks[32];
  int n = 0;
  while (n < 32) { auto p = (uint32_t*)ps_malloc(BLK); if (!p) break; blocks[n++] = p; }
  unsigned long t0 = millis();
  rng = 0x12345678;
  for (int b = 0; b < n; b++) { for (size_t i = 0; i < BLK / 4; i++) blocks[b][i] = xs(); yield(); }
  rng = 0x12345678;
  size_t bad = 0;
  for (int b = 0; b < n; b++) { for (size_t i = 0; i < BLK / 4; i++) if (blocks[b][i] != xs()) bad++; yield(); }
  unsigned long ms = millis() - t0;
  for (int b = 0; b < n; b++) free(blocks[b]);
  result("PSRAM ghi/doc", n > 0 && bad == 0, String(n * BLK / 1024) + " KB da thu, " + bad + " o sai, " + ms + " ms");
}

void testFlash() {
  uint32_t phys = 0;
  esp_flash_get_physical_size(esp_flash_default_chip, &phys);   // doc tu ma JEDEC cua chip that
  result("Flash that 16MB", phys >= 16u * 1024 * 1024,
         String(phys / 1024 / 1024) + " MB (JEDEC), firmware khai " + String(ESP.getFlashChipSize() / 1024 / 1024) + " MB");

  auto part = esp_partition_find_first(ESP_PARTITION_TYPE_DATA, ESP_PARTITION_SUBTYPE_DATA_FAT, NULL);
  if (!part) { result("Flash ghi/doc vung cao", false, "khong thay phan vung FAT (build sai PartitionScheme)"); return; }

  // 4 sector rai deu trong vung FAT (~6MB -> ~16MB). Chip that chi 4MB se ghi/doc sai o day.
  const size_t SEC = 4096;
  static uint8_t w[4096], r[4096];
  size_t bad = 0;
  String where;
  for (int k = 0; k < 4; k++) {
    size_t off = (part->size - SEC) * k / 3;
    off -= off % SEC;
    rng = 0xABC00000u + k;
    for (size_t i = 0; i < SEC; i++) w[i] = (uint8_t)xs();
    esp_partition_erase_range(part, off, SEC);
    esp_partition_write(part, off, w, SEC);
    esp_partition_read(part, off, r, SEC);
    if (memcmp(w, r, SEC) != 0) bad++;
    where += String((part->address + off) / 1024.0 / 1024.0, 1) + "MB ";
  }
  result("Flash ghi/doc vung cao", bad == 0, "tai " + where + "-> " + bad + " sector sai");
}

void setup() {
  WiFi.mode(WIFI_OFF);
  btStop();
  rgbLedWrite(48, 0, 0, 0);
  Serial.begin(115200);
  delay(300);

  float t0 = temperatureRead();
  testInfo();
  testPsram();
  testFlash();
  float t1 = temperatureRead();
  report += "Nhiet do chip: " + String(t0, 1) + "C truoc test, " + String(t1, 1) + "C sau test\n";
  report += String("KET QUA: ") + (failCount == 0 ? "DAT" : "KHONG DAT") + " (" + passCount + " pass, " + failCount + " fail)\n";
}

void loop() {
  static int shown = 0;
  Serial.println("===== N16R8 SELF-TEST =====");
  Serial.print(report);
  Serial.printf("(in lai %d/12, nhiet do hien tai %.1fC)\n\n", shown + 1, temperatureRead());
  if (++shown >= 12) {
    Serial.println("Xong. ESP di ngu, rut USB ra duoc roi.");
    Serial.flush();
    esp_deep_sleep_start();
  }
  delay(5000);
}
