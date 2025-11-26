using System;
using System.IO;
using System.Text.Json;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using OxyPlot;
using OxyPlot.Series;
using OxyPlot.WindowsForms;

class Program
{
    const string ConfigFile = "config.json";
    const string espApIp = "192.168.4.1"; // IP точки доступа ESP
    const int espPort = 8888;

    // ---------- ЛОГИРОВАНИЕ ----------
    static void Log(string msg, string level = "INFO")
    {
        string ts = DateTime.Now.ToString("HH:mm:ss");
        ConsoleColor color = level switch
        {
            "INFO" => ConsoleColor.Cyan,
            "SUCCESS" => ConsoleColor.Green,
            "WARN" => ConsoleColor.Yellow,
            "ERROR" => ConsoleColor.Red,
            _ => ConsoleColor.White
        };
        Console.ForegroundColor = color;
        Console.WriteLine($"[{ts}] [{level}] {msg}");
        Console.ResetColor();
    }

    static JsonElement LoadConfig()
    {
        try
        {
            string json = File.ReadAllText(ConfigFile);
            return JsonSerializer.Deserialize<JsonElement>(json);
        }
        catch (Exception e)
        {
            Log($"Ошибка при загрузке конфига: {e}", "ERROR");
            Environment.Exit(1);
            return default;
        }
    }

    static void ConnectToNetwork(string ssid)
    {
        Log($"Подключение к сети {ssid}...", "INFO");
        try
        {
            Process.Start("netsh", $"wlan connect ssid=\"{ssid}\" name=\"{ssid}\"")?.WaitForExit();
            Thread.Sleep(5000);
            Log($"Подключение к {ssid} выполнено (или в процессе)...", "SUCCESS");
        }
        catch (Exception e)
        {
            Log($"Ошибка подключения: {e.Message}", "ERROR");
        }
    }

    static void SendWifiCredentialsToEsp(string espIp, int espPort, string ssid, string pass)
    {
        Log("Отправка данных на ESP...", "INFO");
        try
        {
            using (TcpClient client = new TcpClient())
            {
                client.Connect(espIp, espPort);
                using (NetworkStream stream = client.GetStream())
                using (StreamReader reader = new StreamReader(stream))
                {
                    string data = $"SET\n{ssid}\n{pass}\n";
                    byte[] bytes = System.Text.Encoding.UTF8.GetBytes(data);
                    stream.Write(bytes, 0, bytes.Length);

                    string response = reader.ReadLine();
                    Log($"Ответ от ESP: {response?.Trim()}", "SUCCESS");
                }
            }
        }
        catch (Exception e)
        {
            Log($"Ошибка при отправке данных на ESP: {e.Message}", "ERROR");
        }
    }

    // ---------- СТРИМИНГ И ГРАФИКИ ----------
    static void StreamFromEspAndPlot()
    {
        try
        {
            Log("Подключение к ESP AP для стриминга...", "INFO");
            ConnectToNetwork("karch_eeg_88005553535");
            Thread.Sleep(3000);

            const int channels = 12;

            // --- Создание формы ---
            var form = new System.Windows.Forms.Form
            {
                Text = "EEG Stream Viewer",
                Width = 1200,
                Height = 800
            };

            var plot = new PlotView { Dock = System.Windows.Forms.DockStyle.Fill };
            var model = new PlotModel { Title = "EEG Real-Time Stream" };

            // --- Оси ---
            model.Axes.Add(new OxyPlot.Axes.LinearAxis
            {
                Position = OxyPlot.Axes.AxisPosition.Left,
                Minimum = -10000,
                Maximum = channels * 40000,
                IsPanEnabled = false,
                IsZoomEnabled = false
            });

            model.Axes.Add(new OxyPlot.Axes.LinearAxis
            {
                Position = OxyPlot.Axes.AxisPosition.Bottom,
                IsPanEnabled = false,
                IsZoomEnabled = false
            });

            // --- Серии ---
            var seriesList = new LineSeries[channels];
            double[] offsets = new double[channels];
            for (int i = 0; i < channels; i++)
            {
                offsets[i] = i * 40000;
                seriesList[i] = new LineSeries
                {
                    Title = $"Ch {i + 1}",
                    StrokeThickness = 1,
                    LineStyle = LineStyle.Solid
                };
                model.Series.Add(seriesList[i]);
            }

            plot.Model = model;
            form.Controls.Add(plot);

            // --- Поток чтения ---
            var worker = new Thread(() =>
            {
                try
                {
                    using var client = new TcpClient();
                    client.Connect(espApIp, espPort);
                    using var stream = client.GetStream();

                    byte[] cmdBytes = System.Text.Encoding.UTF8.GetBytes("GET_ARRAY\n");
                    stream.Write(cmdBytes, 0, cmdBytes.Length);

                    Log("Стриминг начат. Ожидание данных...", "INFO");

                    byte[] buffer = new byte[16384];
                    var sb = new System.Text.StringBuilder();
                    double t = 0;
                    int linesProcessed = 0;

                    while (form.Visible && client.Connected)
                    {
                        if (stream.DataAvailable)
                        {
                            int bytesRead = stream.Read(buffer, 0, buffer.Length);
                            if (bytesRead <= 0) break;

                            sb.Append(System.Text.Encoding.UTF8.GetString(buffer, 0, bytesRead));

                            int newline;
                            while ((newline = sb.ToString().IndexOf('\n')) >= 0)
                            {
                                string line = sb.ToString(0, newline).Trim();
                                sb.Remove(0, newline + 1);

                                string[] nums = line.Split(',');
                                if (nums.Length != channels) continue;

                                for (int i = 0; i < channels; i++)
                                {
                                    if (double.TryParse(nums[i], out double val))
                                        seriesList[i].Points.Add(new DataPoint(t, val + offsets[i]));
                                }

                                t++;
                                linesProcessed++;

                                // ограничиваем длину графика
                                foreach (var s in seriesList)
                                    if (s.Points.Count > 500)
                                        s.Points.RemoveAt(0);
                            }

                            if (linesProcessed % 20 == 0)
                            {
                                plot.Invoke((Action)(() => plot.InvalidatePlot(false)));
                                linesProcessed = 0;
                            }
                        }
                        else
                        {
                            Thread.Sleep(10);
                        }
                    }

                    Log("Стриминг завершён (поток остановлен).", "WARN");
                }
                catch (Exception e)
                {
                    Log($"Ошибка стриминга: {e.Message}", "ERROR");
                }
            });

            worker.IsBackground = true;
            worker.Start();

            System.Windows.Forms.Application.Run(form);
        }
        catch (Exception ex)
        {
            Log($"Ошибка запуска стриминга: {ex.Message}", "ERROR");
        }
    }

    // ---------- MAIN ----------
    [STAThread]
    static void Main()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

        var config = LoadConfig();
        string espName = config.GetProperty("esp_network_name").GetString();
        string espPass = config.GetProperty("esp_network_password").GetString();
        string pcSsid = config.GetProperty("pc_wifi_ssid").GetString();
        string pcPass = config.GetProperty("pc_wifi_password").GetString();

        Log("=== ESP32 Auto-Connector ===", "INFO");

        // Отправка WiFi-данных на ESP
        Task.Run(() =>
        {
            SendWifiCredentialsToEsp(espApIp, espPort, pcSsid, pcPass);
            Log("Ждём 10 секунд, пока ESP применит настройки...", "INFO");
            Thread.Sleep(10000);
        });

        // Открываем форму для стриминга
        StreamFromEspAndPlot();

        // После закрытия формы
        Log("Возврат к домашней сети...", "INFO");
        ConnectToNetwork(pcSsid);
        Log("Готово.", "SUCCESS");
    }
}
