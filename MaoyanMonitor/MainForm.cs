using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MaoyanMonitor
{
    /// <summary>主窗体：配置 + 监控控制 + 实时日志</summary>
    public class MainForm : Form
    {
        // ---- 监控设置控件 ----
        private ComboBox cboMovie;
        private ComboBox cboCinema;
        private TextBox txtUrl;
        private CheckBox chkDates;
        private DateTimePicker dtpStart;
        private DateTimePicker dtpEnd;
        private NumericUpDown numInterval;
        private NumericUpDown numJitter;
        private Button btnParse;
        private string _lastParsedUrl;

        // ---- 邮件设置控件 ----
        private CheckBox chkEmail;
        private ComboBox cboSmtp;
        private ComboBox cboPort;
        private CheckBox chkSsl;
        private TextBox txtSender;
        private TextBox txtPwd;
        private TextBox txtRecv;

        // ---- 按钮 ----
        private Button btnStart;
        private Button btnStop;
        private Button btnSave;
        private Button btnReset;
        private Button btnTest;
        private Button btnClear;

        // ---- 日志与状态 ----
        private TextBox txtLog;
        private Panel pnlDot;
        private Label lblStatus;
        private Label lblSummary;
        private Color _dotColor = Color.Gray;

        private MonitorConfig _config;
        private MonitorEngine _engine;

        public MainForm()
        {
            _config = MonitorConfig.Load();
            BuildUi();
            LoadConfigToControls(_config);
            UpdateSummary();
            SetStatus("已停止", false);
        }

        // ================= UI 构建 =================
        private void BuildUi()
        {
            this.Text = "猫眼电影排片监控";
            this.Font = new Font("Microsoft YaHei UI", 9F);
            this.ClientSize = new Size(960, 615);
            this.MinimumSize = new Size(860, 560);
            this.StartPosition = FormStartPosition.CenterScreen;

            // ---------- 监控设置 ----------
            var grpMonitor = new GroupBox { Text = "监控设置", Location = new Point(12, 10), Size = new Size(345, 225) };

            AddLabel(grpMonitor, "电影名称", 15, 25);
            cboMovie = AddCombo(grpMonitor, 95, 22, 235, new[] { "蜘蛛侠" });

            AddLabel(grpMonitor, "电影院", 15, 58);
            cboCinema = AddCombo(grpMonitor, 95, 55, 235, new[] { "中国电影博物馆" });

            AddLabel(grpMonitor, "影院URL", 15, 91);
            txtUrl = AddText(grpMonitor, 95, 88, 168, false);
            txtUrl.Leave += (s2, e2) => ParseIfChanged();
            txtUrl.KeyDown += (s2, e2) => { if (e2.KeyCode == Keys.Enter) ParseIfChanged(); };

            btnParse = new Button { Text = "解析", Location = new Point(268, 86), Size = new Size(62, 24) };
            btnParse.Click += (s2, e2) => ParseIfChanged();
            grpMonitor.Controls.Add(btnParse);

            chkDates = new CheckBox { Text = "指定日期", Location = new Point(15, 123), AutoSize = true };
            chkDates.CheckedChanged += (s, e) => { dtpStart.Enabled = chkDates.Checked; dtpEnd.Enabled = chkDates.Checked; };
            grpMonitor.Controls.Add(chkDates);

            dtpStart = new DateTimePicker { Location = new Point(100, 121), Size = new Size(100, 21), Format = DateTimePickerFormat.Short };
            dtpEnd = new DateTimePicker { Location = new Point(218, 121), Size = new Size(100, 21), Format = DateTimePickerFormat.Short };
            grpMonitor.Controls.Add(dtpStart);
            grpMonitor.Controls.Add(dtpEnd);
            grpMonitor.Controls.Add(new Label { Text = "~", Location = new Point(204, 124), AutoSize = true });

            AddLabel(grpMonitor, "检查间隔", 15, 158);
            numInterval = AddNumeric(grpMonitor, 95, 155, 90, 60, 3600, 300);
            grpMonitor.Controls.Add(new Label { Text = "秒", Location = new Point(190, 158), AutoSize = true });

            AddLabel(grpMonitor, "随机浮动", 15, 191);
            numJitter = AddNumeric(grpMonitor, 95, 188, 90, 0, 300, 60);
            grpMonitor.Controls.Add(new Label { Text = "秒", Location = new Point(190, 191), AutoSize = true });

            this.Controls.Add(grpMonitor);

            // ---------- 邮件设置 ----------
            var grpEmail = new GroupBox { Text = "邮件通知", Location = new Point(12, 245), Size = new Size(345, 250) };

            chkEmail = new CheckBox { Text = "启用邮件通知", Location = new Point(15, 22), AutoSize = true };
            chkEmail.CheckedChanged += (s, e) => SetEmailControlsEnabled(chkEmail.Checked);
            grpEmail.Controls.Add(chkEmail);

            AddLabel(grpEmail, "SMTP服务器", 15, 55);
            cboSmtp = AddCombo(grpEmail, 95, 52, 235, new[]
            {
                "mail.jangho.com", "smtp.qq.com", "smtp.163.com", "smtp.126.com", "smtp.gmail.com", "smtp.outlook.com"
            });

            AddLabel(grpEmail, "端口", 15, 88);
            cboPort = AddCombo(grpEmail, 95, 85, 70, new[] { "465", "587", "25" });
            chkSsl = new CheckBox { Text = "使用SSL", Location = new Point(175, 88), AutoSize = true };
            grpEmail.Controls.Add(chkSsl);

            AddLabel(grpEmail, "发件邮箱", 15, 121);
            txtSender = AddText(grpEmail, 95, 118, 235, false);

            AddLabel(grpEmail, "密码/授权码", 15, 154);
            txtPwd = AddText(grpEmail, 95, 151, 235, true);

            AddLabel(grpEmail, "收件邮箱", 15, 187);
            txtRecv = AddText(grpEmail, 95, 184, 235, false);

            btnTest = new Button { Text = "发送测试邮件", Location = new Point(95, 215), Size = new Size(110, 26) };
            btnTest.Click += BtnTest_Click;
            grpEmail.Controls.Add(btnTest);

            this.Controls.Add(grpEmail);

            // ---------- 控制按钮 ----------
            btnStart = new Button
            {
                Text = "开始监控", Location = new Point(12, 505), Size = new Size(110, 34),
                BackColor = Color.FromArgb(46, 160, 67), ForeColor = Color.White, FlatStyle = FlatStyle.Flat
            };
            btnStart.FlatAppearance.BorderSize = 0;
            btnStart.Click += BtnStart_Click;
            this.Controls.Add(btnStart);

            btnStop = new Button
            {
                Text = "停止监控", Location = new Point(128, 505), Size = new Size(110, 34),
                BackColor = Color.FromArgb(200, 60, 60), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Enabled = false
            };
            btnStop.FlatAppearance.BorderSize = 0;
            btnStop.Click += BtnStop_Click;
            this.Controls.Add(btnStop);

            btnSave = new Button { Text = "保存配置", Location = new Point(244, 505), Size = new Size(113, 34) };
            btnSave.Click += BtnSave_Click;
            this.Controls.Add(btnSave);

            btnReset = new Button { Text = "重置通知状态", Location = new Point(12, 545), Size = new Size(170, 28) };
            btnReset.Click += BtnReset_Click;
            this.Controls.Add(btnReset);

            btnClear = new Button { Text = "清空日志", Location = new Point(188, 545), Size = new Size(169, 28) };
            btnClear.Click += (s, e) => txtLog.Clear();
            this.Controls.Add(btnClear);

            // ---------- 日志 ----------
            var lblLog = new Label { Text = "运行日志", Location = new Point(370, 12), AutoSize = true };
            this.Controls.Add(lblLog);

            txtLog = new TextBox
            {
                Location = new Point(370, 30), Size = new Size(578, 543),
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(30, 30, 30), ForeColor = Color.FromArgb(220, 220, 220),
                Font = new Font("Consolas", 9F),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            this.Controls.Add(txtLog);

            // ---------- 状态条 ----------
            pnlDot = new Panel { Location = new Point(12, 588), Size = new Size(14, 14), BackColor = Color.Transparent };
            pnlDot.Paint += (s, e) =>
            {
                using (var b = new SolidBrush(_dotColor))
                    e.Graphics.FillEllipse(b, 0, 0, pnlDot.Width - 1, pnlDot.Height - 1);
            };
            pnlDot.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            this.Controls.Add(pnlDot);

            lblStatus = new Label { Text = "状态: 已停止", Location = new Point(32, 587), AutoSize = true };
            lblStatus.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            this.Controls.Add(lblStatus);

            lblSummary = new Label
            {
                Location = new Point(240, 587), Size = new Size(700, 20),
                ForeColor = Color.FromArgb(90, 90, 90),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
            };
            this.Controls.Add(lblSummary);

            this.Load += MainForm_Load;
            this.FormClosing += MainForm_FormClosing;
        }

        // ================= 控件辅助 =================
        private Label AddLabel(Control parent, string text, int x, int y)
        {
            var lbl = new Label { Text = text, Location = new Point(x, y), AutoSize = true };
            parent.Controls.Add(lbl);
            return lbl;
        }

        private ComboBox AddCombo(Control parent, int x, int y, int w, string[] items)
        {
            var cbo = new ComboBox { Location = new Point(x, y), Size = new Size(w, 21), DropDownStyle = ComboBoxStyle.DropDown };
            cbo.Items.AddRange(items);
            parent.Controls.Add(cbo);
            return cbo;
        }

        private TextBox AddText(Control parent, int x, int y, int w, bool password)
        {
            var txt = new TextBox { Location = new Point(x, y), Size = new Size(w, 21) };
            if (password) txt.PasswordChar = '*';
            parent.Controls.Add(txt);
            return txt;
        }

        private NumericUpDown AddNumeric(Control parent, int x, int y, int w, int min, int max, int val)
        {
            var num = new NumericUpDown { Location = new Point(x, y), Size = new Size(w, 21), Minimum = min, Maximum = max, Value = val };
            parent.Controls.Add(num);
            return num;
        }

        private void SetEmailControlsEnabled(bool enabled)
        {
            cboSmtp.Enabled = cboPort.Enabled = chkSsl.Enabled = enabled;
            txtSender.Enabled = txtPwd.Enabled = txtRecv.Enabled = enabled;
            btnTest.Enabled = enabled;
        }

        // ================= 配置 <-> 控件 =================
        private void LoadConfigToControls(MonitorConfig cfg)
        {
            cboMovie.Text = cfg.movie_keyword;
            cboCinema.Text = cfg.cinema_name;
            txtUrl.Text = cfg.cinema_url;
            numInterval.Value = Clamp(cfg.check_interval_seconds, (int)numInterval.Minimum, (int)numInterval.Maximum);
            numJitter.Value = Clamp(cfg.jitter_seconds, (int)numJitter.Minimum, (int)numJitter.Maximum);

            if (cfg.target_dates != null && cfg.target_dates.Count > 0)
            {
                chkDates.Checked = true;
                DateTime first, last;
                if (DateTime.TryParse(cfg.target_dates[0], out first)) dtpStart.Value = first;
                if (DateTime.TryParse(cfg.target_dates[cfg.target_dates.Count - 1], out last)) dtpEnd.Value = last;
            }
            else
            {
                chkDates.Checked = false;
                dtpStart.Value = DateTime.Now.Date;
                dtpEnd.Value = DateTime.Now.Date.AddDays(1);
            }
            dtpStart.Enabled = dtpEnd.Enabled = chkDates.Checked;

            chkEmail.Checked = cfg.email.enabled;
            cboSmtp.Text = cfg.email.smtp_server;
            cboPort.Text = cfg.email.smtp_port.ToString();
            chkSsl.Checked = cfg.email.use_ssl;
            txtSender.Text = cfg.email.sender_email;
            txtPwd.Text = cfg.email.sender_password;
            txtRecv.Text = cfg.email.recipient_email;
            SetEmailControlsEnabled(chkEmail.Checked);
        }

        private void ApplyControlsToConfig(MonitorConfig cfg)
        {
            cfg.movie_keyword = cboMovie.Text.Trim();
            cfg.cinema_name = cboCinema.Text.Trim();
            cfg.cinema_url = txtUrl.Text.Trim();
            cfg.check_interval_seconds = (int)numInterval.Value;
            cfg.jitter_seconds = (int)numJitter.Value;

            cfg.target_dates = new List<string>();
            if (chkDates.Checked)
            {
                DateTime s = dtpStart.Value.Date;
                DateTime e = dtpEnd.Value.Date;
                if (e < s) e = s;
                for (DateTime d = s; d <= e; d = d.AddDays(1))
                    cfg.target_dates.Add(d.ToString("yyyy-MM-dd"));
            }

            cfg.email.enabled = chkEmail.Checked;
            cfg.email.smtp_server = cboSmtp.Text.Trim();
            int port;
            cfg.email.smtp_port = int.TryParse(cboPort.Text.Trim(), out port) ? port : 465;
            cfg.email.use_ssl = chkSsl.Checked;
            cfg.email.sender_email = txtSender.Text.Trim();
            cfg.email.sender_password = txtPwd.Text;
            cfg.email.recipient_email = txtRecv.Text.Trim();
        }

        private int Clamp(int v, int min, int max)
        {
            return Math.Max(min, Math.Min(max, v));
        }

        private bool ValidateConfig(out string err)
        {
            if (string.IsNullOrWhiteSpace(cboMovie.Text)) { err = "请填写电影名称"; return false; }
            if (string.IsNullOrWhiteSpace(txtUrl.Text)) { err = "请填写影院URL"; return false; }
            if (chkEmail.Checked)
            {
                if (string.IsNullOrWhiteSpace(cboSmtp.Text)) { err = "请填写SMTP服务器"; return false; }
                if (string.IsNullOrWhiteSpace(txtSender.Text)) { err = "请填写发件邮箱"; return false; }
                if (string.IsNullOrWhiteSpace(txtRecv.Text)) { err = "请填写收件邮箱"; return false; }
            }
            err = null;
            return true;
        }

        private void UpdateSummary()
        {
            string dates = chkDates.Checked
                ? dtpStart.Value.ToString("MM-dd") + " ~ " + dtpEnd.Value.ToString("MM-dd")
                : "自动(本周末)";
            lblSummary.Text = string.Format("当前配置: {0} · {1} · 目标 {2} · 间隔 {3}s",
                _config.cinema_name, _config.movie_keyword, dates, _config.check_interval_seconds);
        }

        // ================= 按钮事件 =================
        private void BtnStart_Click(object sender, EventArgs e)
        {
            string err;
            if (!ValidateConfig(out err))
            {
                MessageBox.Show(err, "配置不完整", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            ApplyControlsToConfig(_config);
            try { _config.Save(); } catch { }
            UpdateSummary();

            _engine = new MonitorEngine(_config);
            _engine.OnLog += msg => SafeInvoke(() => AppendLog(msg));
            _engine.OnStatus += (text, isErr) => SafeInvoke(() => SetStatus(text, isErr));
            _engine.OnFound += detail => SafeInvoke(() =>
            {
                SetStatus("已发现排片!", false);
                _dotColor = Color.Orange;
                pnlDot.Invalidate();
            });
            _engine.Start();

            btnStart.Enabled = false;
            btnStop.Enabled = true;
            AppendLog("监控已启动");
        }

        private void BtnStop_Click(object sender, EventArgs e)
        {
            if (_engine != null)
            {
                _engine.Stop();
                _engine = null;
            }
            btnStart.Enabled = true;
            btnStop.Enabled = false;
            SetStatus("已停止", false);
        }

        private void BtnSave_Click(object sender, EventArgs e)
        {
            string err;
            if (!ValidateConfig(out err))
            {
                MessageBox.Show(err, "配置不完整", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ApplyControlsToConfig(_config);
            try
            {
                _config.Save();
                UpdateSummary();
                AppendLog("配置已保存（监控中的参数将在下个周期生效）");
            }
            catch (Exception ex)
            {
                MessageBox.Show("保存失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void BtnReset_Click(object sender, EventArgs e)
        {
            if (_engine != null)
            {
                _engine.ResetNotified();
            }
            else
            {
                var st = MonitorState.Load();
                st.notify_count = 0;
                st.notified = false;
                st.error_notified = false;
                st.Save();
            }
            AppendLog("通知状态已重置，发现排片时将重新发送（最多 3 封）");
        }

        private void BtnTest_Click(object sender, EventArgs e)
        {
            string err;
            if (!ValidateConfig(out err))
            {
                MessageBox.Show(err, "配置不完整", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ApplyControlsToConfig(_config);

            btnTest.Enabled = false;
            AppendLog("正在发送测试邮件...");
            // 后台发送，避免卡 UI
            var emailCfg = _config.email;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                bool ok = EmailSender.Send(emailCfg, "【测试】猫眼监控邮件测试",
                    "<p>这是一封测试邮件，说明邮件配置正确。</p><p>时间: " +
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "</p>",
                    msg => SafeInvoke(() => AppendLog(msg)));
                SafeInvoke(() =>
                {
                    btnTest.Enabled = chkEmail.Checked;
                    AppendLog(ok ? "测试邮件发送成功" : "测试邮件发送失败");
                });
            });
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (_engine != null)
            {
                _engine.Stop();
                _engine = null;
            }
        }

        // ================= URL 解析 =================
        private void MainForm_Load(object sender, EventArgs e)
        {
            // 启动时自动解析一次，填充影院/电影下拉框
            if (!string.IsNullOrWhiteSpace(txtUrl.Text))
                ParseCinemaUrl(txtUrl.Text.Trim());
        }

        /// <summary>URL 变化时才解析，避免重复请求</summary>
        private void ParseIfChanged()
        {
            string url = txtUrl.Text.Trim();
            if (string.IsNullOrEmpty(url)) return;
            if (url == _lastParsedUrl) return;
            ParseCinemaUrl(url);
        }

        /// <summary>后台抓取页面并解析影院名与电影列表，填充下拉框</summary>
        private void ParseCinemaUrl(string url)
        {
            btnParse.Enabled = false;
            AppendLog("正在解析: " + url);
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                string cinema = null;
                List<string> movies = null;
                string errMsg = null;
                try
                {
                    string html = MaoyanHttp.Fetch(url);
                    cinema = ShowtimeParser.ParseCinemaName(html);
                    movies = ShowtimeParser.ParseMovieList(html);
                }
                catch (Exception ex)
                {
                    errMsg = ex.Message;
                }
                SafeInvoke(() =>
                {
                    btnParse.Enabled = true;
                    if (errMsg != null)
                    {
                        AppendLog("解析失败: " + errMsg);
                        return;
                    }
                    _lastParsedUrl = url;
                    if (!string.IsNullOrEmpty(cinema))
                        FillCinemaCombo(cinema);
                    if (movies != null && movies.Count > 0)
                    {
                        FillMovieCombo(movies);
                        AppendLog(string.Format("解析成功: 影院「{0}」, 电影 {1} 部", cinema, movies.Count));
                    }
                    else
                    {
                        AppendLog("解析完成: 影院「" + cinema + "」, 未找到电影列表");
                    }
                });
            });
        }

        /// <summary>填充影院下拉框</summary>
        private void FillCinemaCombo(string cinemaName)
        {
            cboCinema.Items.Clear();
            cboCinema.Items.Add(cinemaName);
            cboCinema.SelectedIndex = 0;
        }

        /// <summary>填充电影下拉框（尽量保留当前选择）</summary>
        private void FillMovieCombo(List<string> movies)
        {
            string current = cboMovie.Text.Trim();
            cboMovie.Items.Clear();
            cboMovie.Items.AddRange(movies.ToArray());
            if (string.IsNullOrEmpty(current)) return;

            // 精确匹配
            int idx = cboMovie.Items.IndexOf(current);
            if (idx >= 0) { cboMovie.SelectedIndex = idx; return; }

            // 关键字是某部电影名的子串（如"蜘蛛侠"→"蜘蛛侠：崭新之日"）
            for (int i = 0; i < cboMovie.Items.Count; i++)
            {
                if (cboMovie.Items[i].ToString().Contains(current))
                {
                    cboMovie.SelectedIndex = i;
                    return;
                }
            }
            // 无匹配：保留用户输入的关键字
            cboMovie.Text = current;
        }

        // ================= 日志与状态 =================
        private void AppendLog(string msg)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + msg + Environment.NewLine;
            txtLog.AppendText(line);
        }

        private void SetStatus(string text, bool isError)
        {
            lblStatus.Text = "状态: " + text;
            lblStatus.ForeColor = isError ? Color.FromArgb(200, 60, 60) : Color.Black;
            _dotColor = isError ? Color.FromArgb(200, 60, 60)
                        : (text.Contains("已发现") ? Color.Orange
                        : (text.Contains("监控中") ? Color.FromArgb(46, 160, 67) : Color.Gray));
            pnlDot.Invalidate();
        }

        private void SafeInvoke(Action action)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;
            try { this.BeginInvoke(action); } catch { }
        }
    }
}
