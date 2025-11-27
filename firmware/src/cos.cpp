#include <WiFi.h>
#include <WiFiClient.h>
#include <WiFiAP.h>
#include <Preferences.h>
#include <math.h>

Preferences prefs;
WiFiServer server(8888);
unsigned long lastConnectionAttempt = 0;
const unsigned long CONNECTION_RETRY_INTERVAL = 30000;
bool isConnecting = false;
String savedSSID = "";
String savedPass = "";

void connectToWiFi();
void handleWiFiReconnection();
void printNetworkStatus(WiFiClient& client);
void sendCosineWaveToClient(WiFiClient& client); // Функция для отправки косинуса

void setup() {
  Serial.begin(115200);
  prefs.begin("wifi", false);
  savedSSID = prefs.getString("ssid", "");
  savedPass = prefs.getString("pass", "");
  
  WiFi.mode(WIFI_AP_STA);
  // Изменяем SSID для второй ESP
  WiFi.softAP("karch_eeg_88005553536", "12345678"); // Изменена последняя цифра
  Serial.print("Access Point started. IP: ");
  Serial.println(WiFi.softAPIP());
  
  if (savedSSID != "") {
    connectToWiFi();
  } else {
    Serial.println("No saved Wi-Fi credentials. Waiting for setup...");
  }
  
  server.begin();
  Serial.println("TCP server started on port 8888.");
}

void connectToWiFi() {
  if (savedSSID == "" || isConnecting) return;
  Serial.printf("Attempting to connect to Wi-Fi: %s\n", savedSSID.c_str());
  isConnecting = true;
  WiFi.begin(savedSSID.c_str(), savedPass.c_str());
  lastConnectionAttempt = millis();
}

void handleWiFiReconnection() {
  if (WiFi.status() != WL_CONNECTED && !isConnecting) {
    if (millis() - lastConnectionAttempt >= CONNECTION_RETRY_INTERVAL) {
      if (savedSSID != "") {
        Serial.println("Reconnecting to Wi-Fi...");
        connectToWiFi();
      }
    }
  }
  
  if (isConnecting) {
    if (WiFi.status() == WL_CONNECTED) {
      Serial.println("\n✅ Connected to Wi-Fi!");
      Serial.print("Local IP: ");
      Serial.println(WiFi.localIP());
      isConnecting = false;
    } else if (millis() - lastConnectionAttempt > 15000) {
      Serial.println("\n❌ Failed to connect. Will retry in 30s.");
      isConnecting = false;
    }
  }
}

void printNetworkStatus(WiFiClient& client) {
  client.println("=== ESP32 #2 Network Status ==="); // Изменено название
  client.print("AP SSID: ");
  client.println("karch_eeg_88005553536"); // Изменен SSID
  client.print("AP IP: ");
  client.println(WiFi.softAPIP());
  client.print("Connected to external Wi-Fi: ");
  client.println(WiFi.status() == WL_CONNECTED ? "YES" : "NO");
  if (WiFi.status() == WL_CONNECTED) {
    client.print("Wi-Fi SSID: ");
    client.println(WiFi.SSID());
    client.print("Local IP: ");
    client.println(WiFi.localIP());
  }
  client.println("=============================");
}

// ---------- ФУНКЦИЯ: ОТПРАВКА КОСИНУСОИДАЛЬНОГО СИГНАЛА ----------
void sendCosineWaveToClient(WiFiClient& client) {
  Serial.println("Начало отправки косинусоидального сигнала...");
  unsigned long startTime = millis();
  float time = 0.0f;
  const float frequency = 0.5f; // Частота косинуса (Гц)
  const float amplitude = 100.0f; // Амплитуда
  const float offset = 100.0f; // Смещение
  
  while (client.connected()) {
    // Вычисляем значение косинуса
    float cosineValue = amplitude * cos(2 * PI * frequency * time) + offset;
    
    // Отправляем значение клиенту
    client.println(String(cosineValue, 2));
    
    // Логируем на ESP32
    Serial.printf("Sent cosine value: %.2f\n", cosineValue);
    
    // Обновляем время
    time += 0.1f;
    if (time > 1000.0f) time = 0.0f;
    
    delay(100);
  }
  
  Serial.println("Клиент отключен, остановка отправки косинуса.");
}

void loop() {
  handleWiFiReconnection();
  
  WiFiClient client = server.available();
  if (client) {
    Serial.println("Client connected.");
    client.setTimeout(5000);
    
    String command = client.readStringUntil('\n');
    command.trim();
    
    if (command.startsWith("SET")) {
      String ssid = client.readStringUntil('\n');
      String pass = client.readStringUntil('\n');
      ssid.trim();
      pass.trim();
      
      if (ssid.length() > 0 && pass.length() > 0) {
        Serial.printf("Received credentials:\nSSID: %s\nPASS: %s\n", ssid.c_str(), pass.c_str());
        prefs.putString("ssid", ssid);
        prefs.putString("pass", pass);
        savedSSID = ssid;
        savedPass = pass;
        client.println("OK: Credentials saved. Connecting...");
        connectToWiFi();
      } else {
        client.println("ERROR: Invalid credentials format.");
      }
    } 
    else if (command == "STATUS") {
      printNetworkStatus(client);
    } 
    else if (command == "FORCE_RECONNECT") {
      client.println("Reconnecting...");
      connectToWiFi();
    }
    else if (command == "SINE_STREAM") {
      // Для совместимости с существующим кодом
      client.println("START_SINE_STREAM");
      sendCosineWaveToClient(client); // Отправляем косинус вместо синуса
    }
    else if (command == "COSINE_STREAM") { // НОВАЯ КОМАНДА ДЛЯ КОСИНУСА
      client.println("START_COSINE_STREAM");
      sendCosineWaveToClient(client);
    }
    else {
      client.println("ERROR: Unknown command.");
    }
    
    client.stop();
    Serial.println("Client disconnected.\n");
  }
}