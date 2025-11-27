using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Net.Sockets;
using System.IO;
using System.Threading;
using OxyPlot;
using OxyPlot.Series;
using OxyPlot.Axes;
using System.Text.Json;
using System.Net;
using System.Net.NetworkInformation;
using System.Globalization;

namespace WinFormsApp1
{
    public partial class Form1 : Form
    {
        private PlotModel plotModel;
        private LineSeries series1, series2;
        private List<DataPoint> dataPoints1 = new List<DataPoint>();
        private List<DataPoint> dataPoints2 = new List<DataPoint>();
        private const int BUFFER_SIZE = 200;

        private TcpClient client1, client2;
        private NetworkStream stream1, stream2;
        private StreamReader reader1, reader2;
        private Thread receiveThread1, receiveThread2;
        private bool isReceiving = false;

        private double currentValue1 = 0, currentValue2 = 0;
        private double minValue1 = double.MaxValue, maxValue1 = double.MinValue;
        private double minValue2 = double.MaxValue, maxValue2 = double.MinValue;
        private int dataCount = 0;
        private double timeCounter = 0;

        private string esp1ApSsid = "karch_eeg_88005553535";
        private string esp2ApSsid = "karch_eeg_88005553536";
        private string espApPassword = "12345678";
        private string esp1StaIp = "192.168.137.43";
        private string esp2StaIp = "192.168.137.44";
        private int espPort = 8888;

        private CultureInfo englishCulture = new CultureInfo("en-US");

        public Form1()
        {
            InitializeComponent();
            InitializePlot();
            LoadConfig();
        }

        private void LoadConfig()
        {
            try
            {
                string json = File.ReadAllText("config.json");
                var config = JsonSerializer.Deserialize<JsonElement>(json);

                if (config.TryGetProperty("esp1_network_name", out var esp1Name))
                    esp1ApSsid = esp1Name.GetString();

                if (config.TryGetProperty("esp2_network_name", out var esp2Name))
                    esp2ApSsid = esp2Name.GetString();

                if (config.TryGetProperty("esp_network_password", out var espPass))
                    espApPassword = espPass.GetString();

                if (config.TryGetProperty("esp1_sta_ip", out var esp1StaIpElement))
                    esp1StaIp = esp1StaIpElement.GetString();

                if (config.TryGetProperty("esp2_sta_ip", out var esp2StaIpElement))
                    esp2StaIp = esp2StaIpElement.GetString();

                AddLog("Конфигурация загружена");
            }
            catch (Exception ex)
            {
                AddLog($"Ошибка загрузки конфига: {ex.Message}");
            }
        }

        private void InitializePlot()
        {
            plotModel = new PlotModel { Title = "Синусоидальные и косинусоидальные сигналы ESP32" };

            plotModel.Axes.Add(new LinearAxis
            {
                Position = AxisPosition.Bottom,
                Title = "Время (сек)",
                MajorGridlineStyle = LineStyle.Solid,
                MinorGridlineStyle = LineStyle.Dot,
                MajorGridlineColor = OxyColor.FromRgb(200, 200, 200)
            });

            plotModel.Axes.Add(new LinearAxis
            {
                Position = AxisPosition.Left,
                Title = "Значение",
                MajorGridlineStyle = LineStyle.Solid,
                MinorGridlineStyle = LineStyle.Dot,
                MajorGridlineColor = OxyColor.FromRgb(200, 200, 200)
            });

            series1 = new LineSeries
            {
                Title = "ESP32 #1 (Синус)",
                Color = OxyColors.Blue,
                StrokeThickness = 2,
                MarkerType = MarkerType.None
            };

            series2 = new LineSeries
            {
                Title = "ESP32 #2 (Косинус)",
                Color = OxyColors.Red,
                StrokeThickness = 2,
                MarkerType = MarkerType.None
            };

            plotModel.Series.Add(series1);
            plotModel.Series.Add(series2);

            plotView1.Model = plotModel;
        }

        private void btnStart_Click(object sender, EventArgs e)
        {
            StartReceiving();
        }

        private void btnStop_Click(object sender, EventArgs e)
        {
            StopReceiving();
        }

        private void btnSendCredentials_Click(object sender, EventArgs e)
        {
            SendWifiCredentialsToESP();
        }

        private void btnFindESP_Click(object sender, EventArgs e)
        {
            FindAllESPInNetwork();
        }

        private void btnTestConnection_Click(object sender, EventArgs e)
        {
            TestConnection();
        }

        private void StartReceiving()
        {
            try
            {
                isReceiving = true;

                receiveThread1 = new Thread(() => ReceiveFromESP(1, "192.168.4.1", "SINE_STREAM"));
                receiveThread2 = new Thread(() => ReceiveFromESP(2, "192.168.4.2", "SINE_STREAM"));

                receiveThread1.IsBackground = true;
                receiveThread2.IsBackground = true;

                receiveThread1.Start();
                receiveThread2.Start();

                timerRender.Start();
                btnStart.Enabled = false;
                btnStop.Enabled = true;
                UpdateStatus("Поиск ESP32...");

                AddLog("Запущено подключение к двум ESP32 устройствам");
            }
            catch (Exception ex)
            {
                AddLog($"Ошибка запуска: {ex.Message}");
                UpdateStatus("Ошибка");
            }
        }

        private void StopReceiving()
        {
            isReceiving = false;
            timerRender.Stop();

            try
            {
                receiveThread1?.Abort();
                receiveThread2?.Abort();

                reader1?.Close();
                reader2?.Close();
                stream1?.Close();
                stream2?.Close();
                client1?.Close();
                client2?.Close();
            }
            catch (Exception ex)
            {
                AddLog($"Ошибка при остановке: {ex.Message}");
            }

            btnStart.Enabled = true;
            btnStop.Enabled = false;
            UpdateStatus("Остановлено");
            AddLog("Приём данных остановлен");
        }

        private void ReceiveFromESP(int espNumber, string defaultApIp, string command)
        {
            try
            {
                UpdateStatus($"Поиск ESP32 #{espNumber}...");

                string espIp = FindESPInNetwork(espNumber, defaultApIp);

                if (string.IsNullOrEmpty(espIp))
                {
                    AddLog($"ESP{espNumber}: Не удалось найти ESP32 в сети");
                    return;
                }

                AddLog($"ESP{espNumber}: Попытка подключения к {espIp}:{espPort}");

                var client = new TcpClient();

                try
                {
                    var result = client.BeginConnect(espIp, espPort, null, null);
                    bool connected = result.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(5));

                    if (!connected)
                    {
                        AddLog($"ESP{espNumber}: Таймаут подключения к {espIp}:{espPort}");
                        client.Close();
                        return;
                    }

                    client.EndConnect(result);
                    AddLog($"ESP{espNumber}: TCP подключение установлено");
                }
                catch (SocketException sex)
                {
                    AddLog($"ESP{espNumber}: Ошибка сокета: {sex.SocketErrorCode} - {sex.Message}");
                    return;
                }
                catch (Exception ex)
                {
                    AddLog($"ESP{espNumber}: Ошибка подключения: {ex.Message}");
                    return;
                }

                var stream = client.GetStream();
                var reader = new StreamReader(stream, Encoding.UTF8);

                if (espNumber == 1)
                {
                    client1 = client;
                    stream1 = stream;
                    reader1 = reader;
                }
                else
                {
                    client2 = client;
                    stream2 = stream;
                    reader2 = reader;
                }

                AddLog($"ESP{espNumber}: Потоки инициализированы");

                try
                {
                    byte[] cmdBytes = Encoding.UTF8.GetBytes(command + "\n");
                    stream.Write(cmdBytes, 0, cmdBytes.Length);
                    AddLog($"ESP{espNumber}: Команда {command} отправлена");
                }
                catch (Exception ex)
                {
                    AddLog($"ESP{espNumber}: Ошибка отправки команды: {ex.Message}");
                    return;
                }

                try
                {
                    string confirmation = reader.ReadLine();
                    AddLog($"ESP{espNumber}: Получен ответ: '{confirmation}'");

                    if (confirmation == "START_SINE_STREAM" || confirmation == "START_COSINE_STREAM")
                    {
                        AddLog($"ESP{espNumber}: Начало приёма данных");
                        UpdateStatus("Приём данных...");

                        while (isReceiving && client.Connected)
                        {
                            try
                            {
                                if (stream.DataAvailable)
                                {
                                    string line = reader.ReadLine();
                                    if (!string.IsNullOrEmpty(line))
                                    {
                                        line = line.Trim();

                                        if (ParseDouble(line, out double value))
                                        {
                                            this.Invoke(new Action(() =>
                                            {
                                                UpdateESPData(espNumber, value);
                                            }));
                                        }
                                        else
                                        {
                                            AddLog($"ESP{espNumber}: Нечисловые данные: '{line}'");
                                        }
                                    }
                                }
                                Thread.Sleep(10);
                            }
                            catch (IOException ioex)
                            {
                                AddLog($"ESP{espNumber}: Ошибка ввода-вывода: {ioex.Message}");
                                break;
                            }
                            catch (Exception ex)
                            {
                                AddLog($"ESP{espNumber}: Ошибка в цикле чтения: {ex.Message}");
                                break;
                            }
                        }
                    }
                    else
                    {
                        AddLog($"ESP{espNumber}: Неверный ответ от ESP: '{confirmation}'");
                        UpdateStatus("Ошибка протокола");
                    }
                }
                catch (Exception ex)
                {
                    AddLog($"ESP{espNumber}: Ошибка чтения подтверждения: {ex.Message}");
                }
            }
            catch (ThreadAbortException)
            {
                AddLog($"ESP{espNumber}: Поток принудительно остановлен");
            }
            catch (Exception ex)
            {
                AddLog($"ESP{espNumber}: Критическая ошибка: {ex.Message}");
                UpdateStatus("Ошибка подключения");
            }
            finally
            {
                AddLog($"ESP{espNumber}: Завершение работы потока");
            }
        }

        private bool ParseDouble(string text, out double result)
        {
            if (double.TryParse(text, NumberStyles.Float, englishCulture, out result))
            {
                return true;
            }

            if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out result))
            {
                return true;
            }

            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
            {
                return true;
            }

            string normalizedText = text.Replace(',', '.');
            if (double.TryParse(normalizedText, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
            {
                return true;
            }

            result = 0;
            return false;
        }

        private string FindESPInNetwork(int espNumber, string defaultApIp)
        {
            try
            {
                AddLog($"=== Начало поиска ESP32 #{espNumber} ===");

                AddLog($"Проверка AP режима ({defaultApIp})...");
                if (CheckPort(defaultApIp, espPort))
                {
                    AddLog($"✓ ESP32 #{espNumber} найден в AP режиме: {defaultApIp}");
                    return defaultApIp;
                }

                string staIp = espNumber == 1 ? esp1StaIp : esp2StaIp;
                AddLog($"Проверка STA режима ({staIp})...");
                if (CheckPort(staIp, espPort))
                {
                    AddLog($"✓ ESP32 #{espNumber} найден в STA режиме: {staIp}");
                    return staIp;
                }

                string network = "192.168.137.";
                AddLog($"Сканируем сеть {network}40-60 для ESP#{espNumber}");
                for (int i = 40; i < 60; i++)
                {
                    string ip = network + i;
                    if (CheckPort(ip, espPort))
                    {
                        AddLog($"✓ ESP32 #{espNumber} найден: {ip}");
                        if (espNumber == 1) esp1StaIp = ip;
                        else esp2StaIp = ip;
                        return ip;
                    }
                }

                AddLog($"✗ ESP32 #{espNumber} не найден");
                return null;
            }
            catch (Exception ex)
            {
                AddLog($"Ошибка поиска ESP#{espNumber}: {ex.Message}");
                return null;
            }
        }

        private void FindAllESPInNetwork()
        {
            AddLog("=== Поиск всех ESP32 ===");
            string esp1Ip = FindESPInNetwork(1, "192.168.4.1");
            string esp2Ip = FindESPInNetwork(2, "192.168.4.2");

            if (esp1Ip != null && esp2Ip != null)
            {
                AddLog("✓ Обе ESP32 найдены");
                UpdateStatus("ESP32 найдены");
            }
            else if (esp1Ip != null)
            {
                AddLog("✓ ESP32 #1 найдена, ESP32 #2 не найдена");
                UpdateStatus("Найдена одна ESP32");
            }
            else if (esp2Ip != null)
            {
                AddLog("✓ ESP32 #2 найдена, ESP32 #1 не найдена");
                UpdateStatus("Найдена одна ESP32");
            }
            else
            {
                AddLog("✗ ESP32 не найдены");
                UpdateStatus("ESP32 не найдены");
            }
        }

        private bool CheckPort(string ip, int port)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    client.ReceiveTimeout = 1000;
                    client.SendTimeout = 1000;

                    var result = client.BeginConnect(ip, port, null, null);
                    bool connected = result.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(1000));

                    if (connected)
                    {
                        client.EndConnect(result);
                        return true;
                    }
                    else
                    {
                        client.Close();
                        return false;
                    }
                }
            }
            catch (SocketException)
            {
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void UpdateESPData(int espNumber, double value)
        {
            dataCount++;
            timeCounter += 0.1;

            if (espNumber == 1)
            {
                currentValue1 = value;
                dataPoints1.Add(new DataPoint(timeCounter, value));

                if (value < minValue1) minValue1 = value;
                if (value > maxValue1) maxValue1 = value;

                lblCurrentValue1.Text = $"ESP1: {value:F2}";
                lblMinValue1.Text = $"Min: {minValue1:F2}";
                lblMaxValue1.Text = $"Max: {maxValue1:F2}";

                if (dataPoints1.Count > BUFFER_SIZE)
                    dataPoints1.RemoveAt(0);
            }
            else
            {
                currentValue2 = value;
                dataPoints2.Add(new DataPoint(timeCounter, value));

                if (value < minValue2) minValue2 = value;
                if (value > maxValue2) maxValue2 = value;

                lblCurrentValue2.Text = $"ESP2: {value:F2}";
                lblMinValue2.Text = $"Min: {minValue2:F2}";
                lblMaxValue2.Text = $"Max: {maxValue2:F2}";

                if (dataPoints2.Count > BUFFER_SIZE)
                    dataPoints2.RemoveAt(0);
            }

            lblDataCount.Text = $"Получено: {dataCount} точек";

            if (dataCount % 50 == 0)
            {
                AddLog($"Получено {dataCount} значений");
            }
        }

        private void timerRender_Tick(object sender, EventArgs e)
        {
            UpdatePlot();
        }

        private void UpdatePlot()
        {
            try
            {
                series1.Points.Clear();
                series2.Points.Clear();

                foreach (var point in dataPoints1)
                    series1.Points.Add(point);

                foreach (var point in dataPoints2)
                    series2.Points.Add(point);

                plotModel.InvalidatePlot(true);
            }
            catch (Exception ex)
            {
                AddLog($"Ошибка обновления графика: {ex.Message}");
            }
        }

        private void AddLog(string message)
        {
            if (lstLog.InvokeRequired)
            {
                lstLog.Invoke(new Action<string>(AddLog), message);
                return;
            }

            string timestamp = DateTime.Now.ToString("HH:mm:ss");
            lstLog.Items.Add($"[{timestamp}] {message}");
            lstLog.SelectedIndex = lstLog.Items.Count - 1;
            lstLog.SelectedIndex = -1;

            if (lstLog.Items.Count > 1000)
                lstLog.Items.RemoveAt(0);
        }

        private void UpdateStatus(string status)
        {
            if (lblStatus.InvokeRequired)
            {
                lblStatus.Invoke(new Action<string>(UpdateStatus), status);
                return;
            }

            lblStatus.Text = $"Статус: {status}";
            lblStatus.ForeColor = status switch
            {
                "Приём данных..." => Color.Green,
                "Поиск ESP32..." => Color.Blue,
                "ESP32 найдены" => Color.DarkGreen,
                "Найдена одна ESP32" => Color.Orange,
                "Ошибка" => Color.Red,
                "Остановлено" => Color.Gray,
                _ => Color.Black
            };
        }

        private void Form1_FormClosing(object sender, FormClosingEventArgs e)
        {
            StopReceiving();
        }

        private void SendWifiCredentialsToESP()
        {
            try
            {
                AddLog("Отправка WiFi credentials к ESP32...");

                // Отправляем на первую ESP32
                SendCredentialsToESP("192.168.4.1", "ESP32 #1");

                // Ждем немного перед отправкой на вторую
                Thread.Sleep(2000);

                // Отправляем на вторую ESP32
                SendCredentialsToESP("192.168.4.2", "ESP32 #2");

                AddLog("WiFi credentials отправлены на обе ESP32");
            }
            catch (Exception ex)
            {
                AddLog($"Ошибка отправки credentials: {ex.Message}");
            }
        }

        private void SendCredentialsToESP(string ip, string espName)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    client.Connect(ip, espPort);
                    using (var stream = client.GetStream())
                    {
                        string homeWifiSsid = "MyHomeWiFi";
                        string homeWifiPass = "MyPassword";

                        string data = $"SET\n{homeWifiSsid}\n{homeWifiPass}\n";
                        byte[] bytes = Encoding.UTF8.GetBytes(data);
                        stream.Write(bytes, 0, bytes.Length);

                        StreamReader reader = new StreamReader(stream);
                        string response = reader.ReadLine();
                        AddLog($"{espName} ответ: {response}");

                        if (response.Contains("OK"))
                        {
                            AddLog($"WiFi credentials успешно отправлены на {espName}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AddLog($"Ошибка отправки credentials на {espName}: {ex.Message}");
            }
        }

        private void TestConnection()
        {
            AddLog("=== ТЕСТ ПОДКЛЮЧЕНИЯ ===");

            TestESPConnection("192.168.4.1", "ESP32 #1 (AP)");
            TestESPConnection("192.168.4.2", "ESP32 #2 (AP)");
            TestESPConnection(esp1StaIp, "ESP32 #1 (STA)");
            TestESPConnection(esp2StaIp, "ESP32 #2 (STA)");

            AddLog("=== ТЕСТ ЗАВЕРШЕН ===");
        }

        private void TestESPConnection(string ip, string espName)
        {
            AddLog($"Тест {espName} ({ip}):");
            if (CheckPort(ip, espPort))
            {
                AddLog($"✓ Порт 8888 открыт на {ip}");
            }
            else
            {
                AddLog($"✗ Порт 8888 закрыт на {ip}");
            }
        }
    }
}