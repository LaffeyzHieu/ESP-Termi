#pragma once
#include <Arduino.h>

void ledsBegin();
void ledsUpdate();          // goi lien tuc trong loop(): chay hieu ung blink
void ledsAll(bool on);      // bat/tat ca, tat che do blink
void ledsBlink();           // bat lai che do blink
bool ledsSetPin(int gpio, bool on);
String ledsState();         // vd "4=1 5=0 6=0 (blink)"
