using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MaoyanMonitor
{
    /// <summary>运行时状态（持久化到 state.json，避免重启后重复通知）</summary>
    public class MonitorState
    {
        /// <summary>已发送的通知邮件数（达到 3 封后停止发送）</summary>
        public int notify_count { get; set; }
        public bool notified { get; set; }
        public bool error_notified { get; set; }
        public string last_check { get; set; }

        /// <summary>最多连续发送的通知邮件数</summary>
        public const int MaxNotifyCount = 3;

        public static string StatePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "state.json"); }
        }

        public static MonitorState Load()
        {
            try
            {
                if (File.Exists(StatePath))
                {
                    var ser = new JavaScriptSerializer();
                    var s = ser.Deserialize<MonitorState>(File.ReadAllText(StatePath));
                    if (s != null)
                    {
                        // 兼容旧版 state.json：旧版只有 notified 字段，
                        // notified=true 表示已发过 1 封，按 1 封计
                        if (s.notify_count <= 0 && s.notified)
                            s.notify_count = 1;
                        if (s.notify_count > 0)
                            s.notified = true;
                        return s;
                    }
                }
            }
            catch { }
            return new MonitorState();
        }

        public void Save()
        {
            try
            {
                var ser = new JavaScriptSerializer();
                File.WriteAllText(StatePath, ser.Serialize(this));
            }
            catch { }
        }
    }

    /// <summary>
    /// 监控引擎：在后台线程中循环检查猫眼排片，通过事件向 UI 汇报。
    /// 配置对象由外部共享，可在运行时修改并在下个周期生效。
    /// </summary>
    public class MonitorEngine
    {
        private readonly MonitorConfig _config;
        private MonitorState _state;
        private CancellationTokenSource _cts;
        private Thread _thread;
        private HttpClient _client;
        private readonly Random _rand = new Random();
        private int _consecutiveErrors;
        private int _checkCount;

        /// <summary>日志事件（后台线程触发，UI 需自行 BeginInvoke）</summary>
        public event Action<string> OnLog;
        /// <summary>状态事件：状态文本, 是否异常</summary>
        public event Action<string, bool> OnStatus;
        /// <summary>发现排片事件</summary>
        public event Action<string> OnFound;

        public bool IsRunning { get; private set; }

        public MonitorEngine(MonitorConfig config)
        {
            _config = config;
        }

        public void Start()
        {
            if (IsRunning) return;

            _state = MonitorState.Load();
            _cts = new CancellationTokenSource();
            _consecutiveErrors = 0;
            _checkCount = 0;

            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            _client = new HttpClient(handler);
            _client.Timeout = TimeSpan.FromSeconds(15);
            _client.DefaultRequestHeaders.Add("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
            _client.DefaultRequestHeaders.Add("Accept",
                "text/html,application/xhtml+xml,application/xml;q=0.9,image/webp,*/*;q=0.8");
            _client.DefaultRequestHeaders.Add("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
            _client.DefaultRequestHeaders.Add("Referer", "https://www.maoyan.com/");

            IsRunning = true;
            _thread = new Thread(RunLoop) { IsBackground = true, Name = "MaoyanMonitor" };
            _thread.Start();
        }

        public void Stop()
        {
            if (!IsRunning) return;
            _cts.Cancel();
            try { _thread.Join(3000); } catch { }
            IsRunning = false;
            if (_client != null) { _client.Dispose(); _client = null; }
        }

        /// <summary>重置"已通知"状态，允许再次发送（最多再发 3 封）</summary>
        public void ResetNotified()
        {
            if (_state != null)
            {
                _state.notify_count = 0;
                _state.notified = false;
                _state.error_notified = false;
                _state.Save();
            }
        }

        private void RunLoop()
        {
            Log("==================================================");
            Log("猫眼排片监控启动");
            Log("影院: " + _config.cinema_name + " | 电影: " + _config.movie_keyword);
            Status("监控中", false);

            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    _checkCount++;
                    Log("--- 第 " + _checkCount + " 次检查 ---");
                    _state.last_check = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

                    var result = DoCheck(_config);

                    if (result.Found)
                    {
                        Log("发现排片!\n" + result.Detail);
                        _consecutiveErrors = 0;
                        _state.error_notified = false;
                        Status("已发现排片!", false);

                        if (_state.notify_count < MonitorState.MaxNotifyCount)
                        {
                            string subject = "【有票了】" + _config.cinema_name + " - " +
                                             _config.movie_keyword + " 目标日期有排片!";
                            string body =
                                "<h2>发现排片!</h2>" +
                                "<p><b>影院:</b> " + _config.cinema_name + "</p>" +
                                "<p><b>电影:</b> " + _config.movie_keyword + "</p>" +
                                "<p><b>时间:</b> " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "</p>" +
                                "<p><b>通知:</b> 第 " + (_state.notify_count + 1) + "/" +
                                MonitorState.MaxNotifyCount + " 封</p>" +
                                "<hr><h3>详情:</h3>" +
                                "<pre style='white-space:pre-wrap;'>" + result.Detail + "</pre>" +
                                "<hr><p><a href='" + _config.cinema_url + "'>前往猫眼购票</a></p>";
                            bool ok = EmailSender.Send(_config.email, subject, body, Log);
                            if (ok)
                            {
                                _state.notify_count++;
                                _state.notified = true;
                                _state.Save();
                                if (_state.notify_count >= MonitorState.MaxNotifyCount)
                                    Log("第 " + _state.notify_count + " 封通知已发送，共 " +
                                        MonitorState.MaxNotifyCount + " 封，停止发送");
                                else
                                    Log("第 " + _state.notify_count + "/" +
                                        MonitorState.MaxNotifyCount + " 封通知已发送");
                            }
                            else
                            {
                                Log("邮件未发出，下次检查会重试");
                            }
                        }
                        else
                        {
                            Log("已发送 " + MonitorState.MaxNotifyCount + " 封通知，停止发送");
                        }
                        var foundHandler = OnFound;
                        if (foundHandler != null) foundHandler(result.Detail);
                    }
                    else
                    {
                        Log("暂无排片: " + result.Detail);
                        if (result.IsError)
                        {
                            _consecutiveErrors++;
                            Status("异常: " + result.Detail, true);
                            // 连续失败3次发告警邮件（只发一次）
                            if (_consecutiveErrors >= 3 && !_state.error_notified)
                            {
                                string errSubject = "【监控异常】猫眼监控连续失败 " + _consecutiveErrors + " 次";
                                string errBody =
                                    "<h2>监控异常告警</h2>" +
                                    "<p>猫眼排片监控连续 " + _consecutiveErrors + " 次检查失败。</p>" +
                                    "<p><b>最近错误:</b> " + result.Detail + "</p>" +
                                    "<p><b>时间:</b> " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "</p>" +
                                    "<p>可能原因：验证码拦截、网站故障、网络问题。</p>" +
                                    "<p>程序仍在运行，会自动退避重试。</p>";
                                EmailSender.Send(_config.email, errSubject, errBody, Log);
                                _state.error_notified = true;
                                Log("异常告警邮件已发送");
                            }
                            if (_consecutiveErrors >= 5)
                            {
                                int backoff = _rand.Next(600, 901);
                                Log("连续错误过多，退避 " + backoff + "s");
                                _state.Save();
                                WaitWithCountdown(backoff, "退避重试 · 下次检查 ", true);
                                _consecutiveErrors = 0;
                                continue;
                            }
                        }
                        else
                        {
                            if (_state.error_notified)
                            {
                                Log("监控恢复正常");
                                _state.error_notified = false;
                            }
                            _consecutiveErrors = 0;
                            Status("监控中 · 暂无排片", false);
                        }
                    }

                    _state.Save();
                }
                catch (Exception ex)
                {
                    Log("异常: " + ex.Message);
                    _consecutiveErrors++;
                }

                // 随机化等待（读取最新配置，支持运行时修改间隔）
                int interval = _config.check_interval_seconds;
                int jitter = _config.jitter_seconds;
                int wait = Math.Max(60, interval + _rand.Next(-jitter, jitter + 1));
                Log("下次检查: " + wait + "s 后");
                WaitWithCountdown(wait, "监控中 · 下次检查 ", false);
            }

            _state.Save();
            Log("监控已停止");
            Status("已停止", false);
        }

        private CheckResult DoCheck(MonitorConfig cfg)
        {
            try
            {
                HttpResponseMessage resp = _client.GetAsync(cfg.cinema_url).GetAwaiter().GetResult();
                int code = (int)resp.StatusCode;
                if (code == 403)
                {
                    Log("收到 403，可能被反爬拦截");
                    return new CheckResult(false, "error: 403 forbidden", true);
                }
                if (code != 200)
                {
                    Log("异常状态码: " + code);
                    return new CheckResult(false, "error: status " + code, true);
                }

                string html = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                var targetDates = cfg.GetTargetDates();
                Log("目标日期: " + FormatDates(targetDates));
                return ShowtimeParser.Check(html, cfg.movie_keyword, targetDates);
            }
            catch (TaskCanceledException)
            {
                Log("请求超时");
                return new CheckResult(false, "error: timeout", true);
            }
            catch (HttpRequestException ex)
            {
                Log("连接失败: " + ex.Message);
                return new CheckResult(false, "error: connection failed", true);
            }
            catch (Exception ex)
            {
                Log("请求异常: " + ex.Message);
                return new CheckResult(false, "error: " + ex.Message, true);
            }
        }

        private string FormatDates(System.Collections.Generic.List<DateTime> dates)
        {
            var sb = new StringBuilder();
            foreach (var d in dates)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(d.ToString("yyyy-MM-dd"));
            }
            return sb.ToString();
        }

        /// <summary>可中断的倒计时等待，每秒刷新一次状态栏</summary>
        private void WaitWithCountdown(int totalSeconds, string prefix, bool isError)
        {
            for (int remaining = totalSeconds; remaining > 0; remaining--)
            {
                Status(prefix + remaining + "s", isError);
                if (_cts.Token.WaitHandle.WaitOne(1000)) return; // 被取消则立即退出
            }
        }

        private void Log(string msg)
        {
            var handler = OnLog;
            if (handler != null) handler(msg);
        }

        private void Status(string text, bool isError)
        {
            var handler = OnStatus;
            if (handler != null) handler(text, isError);
        }
    }
}
