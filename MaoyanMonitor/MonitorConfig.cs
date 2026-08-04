using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace MaoyanMonitor
{
    /// <summary>邮件通知配置</summary>
    public class EmailConfig
    {
        public bool enabled { get; set; }
        public string smtp_server { get; set; }
        public int smtp_port { get; set; }
        public bool use_ssl { get; set; }
        public string sender_email { get; set; }
        public string sender_password { get; set; }
        public string recipient_email { get; set; }

        public EmailConfig()
        {
            enabled = true;
            smtp_server = "mail.jangho.com";
            smtp_port = 465;
            use_ssl = true;
            sender_email = "";
            sender_password = "";
            recipient_email = "";
        }
    }

    /// <summary>监控总配置</summary>
    public class MonitorConfig
    {
        public string cinema_url { get; set; }
        public string cinema_name { get; set; }
        public string movie_keyword { get; set; }
        public List<string> target_dates { get; set; }
        public int check_interval_seconds { get; set; }
        public int jitter_seconds { get; set; }
        public EmailConfig email { get; set; }

        public MonitorConfig()
        {
            cinema_url = "https://www.maoyan.com/cinema/181?poi=1436410";
            cinema_name = "中国电影博物馆";
            movie_keyword = "蜘蛛侠";
            target_dates = new List<string>();
            check_interval_seconds = 300;
            jitter_seconds = 60;
            email = new EmailConfig();
        }

        /// <summary>配置文件路径（与 exe 同目录）</summary>
        public static string ConfigPath
        {
            get
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(dir, "config.json");
            }
        }

        /// <summary>从磁盘加载配置，不存在则返回默认配置</summary>
        public static MonitorConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    var ser = new JavaScriptSerializer();
                    var cfg = ser.Deserialize<MonitorConfig>(json);
                    if (cfg != null)
                    {
                        if (cfg.email == null) cfg.email = new EmailConfig();
                        if (cfg.target_dates == null) cfg.target_dates = new List<string>();
                        return cfg;
                    }
                }
            }
            catch
            {
                // 配置损坏时回退到默认配置
            }
            return new MonitorConfig();
        }

        /// <summary>保存配置到磁盘</summary>
        public void Save()
        {
            var ser = new JavaScriptSerializer();
            string json = ser.Serialize(this);
            File.WriteAllText(ConfigPath, json);
        }

        /// <summary>计算目标日期（若未指定则自动取本周末）</summary>
        public List<DateTime> GetTargetDates()
        {
            var result = new List<DateTime>();
            if (target_dates != null)
            {
                foreach (string s in target_dates)
                {
                    DateTime d;
                    if (DateTime.TryParse(s, out d))
                        result.Add(d.Date);
                }
            }
            if (result.Count == 0)
            {
                // 自动计算本周末（周六、周日）
                DateTime today = DateTime.Now.Date;
                int weekday = (int)today.DayOfWeek; // 0=周日 ... 6=周六
                int daysToSat = ((int)DayOfWeek.Saturday - weekday + 7) % 7;
                if (daysToSat == 0 && today.DayOfWeek != DayOfWeek.Saturday) daysToSat = 7;
                DateTime sat = today.AddDays(daysToSat);
                result.Add(sat);
                result.Add(sat.AddDays(1));
                if (today.DayOfWeek == DayOfWeek.Saturday || today.DayOfWeek == DayOfWeek.Sunday)
                    result.Add(today);
            }
            return result;
        }
    }
}
