// Sketch test cho EspRemoteFlash: nhap nhay LED, in log, nhan lenh qua serial.
bool blinkMode = true;
bool ledOn = false;
unsigned long lastBlink = 0, lastLog = 0;

void setLed(bool on) {
  ledOn = on;
  digitalWrite(LED_BUILTIN, on ? HIGH : LOW);
}

void setup() {
  Serial.begin(115200);
  pinMode(LED_BUILTIN, OUTPUT);
  delay(200);
  Serial.println("Hello from HelloEsp v1!");
}

void loop() {
  unsigned long now = millis();

  if (blinkMode && now - lastBlink > 500) {
    lastBlink = now;
    setLed(!ledOn);
  }

  if (now - lastLog > 1000) {
    lastLog = now;
    Serial.printf("[%lu] alive, led=%s\n", now, ledOn ? "on" : "off");
  }

  if (Serial.available()) {
    String cmd = Serial.readStringUntil('\n');
    cmd.trim();
    if (cmd == "led on")        { blinkMode = false; setLed(true);  Serial.println("LED = ON"); }
    else if (cmd == "led off")  { blinkMode = false; setLed(false); Serial.println("LED = OFF"); }
    else if (cmd == "blink")    { blinkMode = true;                 Serial.println("LED = BLINK"); }
    else if (cmd.length())      { Serial.println("? lenh la: " + cmd); }
  }
}
