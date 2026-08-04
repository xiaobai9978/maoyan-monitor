using System;
using System.IO;
using System.Net;
using System.Net.Mail;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace MaoyanMonitor
{
    /// <summary>
    /// SMTP 邮件发送器。
    /// 465 端口使用隐式 SSL（SMTPS），通过 TcpClient+SslStream 手工实现，
    /// 绕开 .NET Framework SmtpClient 不支持 465 隐式 SSL 的限制；
    /// 587/25 端口回退到 SmtpClient（STARTTLS）。
    /// </summary>
    public static class EmailSender
    {
        /// <summary>发送 HTML 邮件，成功返回 true。</summary>
        public static bool Send(EmailConfig cfg, string subject, string body, Action<string> log)
        {
            if (cfg == null || !cfg.enabled)
            {
                if (log != null) log("邮件通知已禁用");
                return false;
            }

            try
            {
                if (cfg.use_ssl && cfg.smtp_port == 465)
                    return SendViaSmtps(cfg, subject, body, log);
                return SendViaSmtpClient(cfg, subject, body, log);
            }
            catch (Exception ex)
            {
                if (log != null) log("邮件发送失败: " + ex.Message);
                return false;
            }
        }

        // ================= 465 隐式 SSL：手工 SMTPS =================
        private static bool SendViaSmtps(EmailConfig cfg, string subject, string body, Action<string> log)
        {
            TcpClient tcp = null;
            SslStream ssl = null;
            StreamReader reader = null;
            StreamWriter writer = null;
            try
            {
                tcp = new TcpClient();
                if (!tcp.ConnectAsync(cfg.smtp_server, cfg.smtp_port).Wait(20000))
                {
                    if (log != null) log("连接 " + cfg.smtp_server + ":" + cfg.smtp_port + " 超时");
                    return false;
                }
                tcp.ReceiveTimeout = 20000;
                tcp.SendTimeout = 20000;

                // 隐式 SSL：TCP 连接后立即升级为 TLS（跳过证书校验，个人脚本兜底）
                ssl = new SslStream(tcp.GetStream(), false, delegate { return true; }, null);
                // server requires TLS1.2; explicit protocol (default negotiation can fail)
                ssl.AuthenticateAsClient(cfg.smtp_server, null, SslProtocols.Tls12, false);
                ssl.ReadTimeout = 20000;
                ssl.WriteTimeout = 20000;

                var utf8 = new UTF8Encoding(false);
                reader = new StreamReader(ssl, utf8);
                writer = new StreamWriter(ssl, utf8) { AutoFlush = true };

                Expect(reader, 220, "服务器就绪");

                SendLine(writer, "EHLO " + cfg.smtp_server);
                Expect(reader, 250, "EHLO");

                // AUTH LOGIN 交互式认证
                SendLine(writer, "AUTH LOGIN");
                Expect(reader, 334, "AUTH LOGIN 用户名提示");
                SendLine(writer, Convert.ToBase64String(Encoding.UTF8.GetBytes(cfg.sender_email)));
                Expect(reader, 334, "AUTH LOGIN 密码提示");
                SendLine(writer, Convert.ToBase64String(Encoding.UTF8.GetBytes(cfg.sender_password)));
                Expect(reader, 235, "SMTP 认证");

                SendLine(writer, "MAIL FROM:<" + cfg.sender_email + ">");
                Expect(reader, 250, "MAIL FROM");

                SendLine(writer, "RCPT TO:<" + cfg.recipient_email + ">");
                Expect(reader, 250, "RCPT TO");

                SendLine(writer, "DATA");
                Expect(reader, 354, "DATA");

                // 构造符合 MIME 规范的邮件（base64 正文按 76 字符折行）
                string subjectEncoded = "=?utf-8?B?" +
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(subject)) + "?=";
                string bodyB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(body));

                var mail = new StringBuilder();
                mail.Append("From: <").Append(cfg.sender_email).Append(">\r\n");
                mail.Append("To: <").Append(cfg.recipient_email).Append(">\r\n");
                mail.Append("Subject: ").Append(subjectEncoded).Append("\r\n");
                mail.Append("MIME-Version: 1.0\r\n");
                mail.Append("Content-Type: text/html; charset=utf-8\r\n");
                mail.Append("Content-Transfer-Encoding: base64\r\n");
                mail.Append("Date: ").Append(DateTime.Now.ToString("R")).Append("\r\n");
                mail.Append("\r\n");
                mail.Append(WrapBase64(bodyB64));
                mail.Append("\r\n.\r\n");

                writer.Write(mail.ToString());

                Expect(reader, 250, "DATA 投递");
                try { SendLine(writer, "QUIT"); } catch { }

                if (log != null) log("邮件发送成功 -> " + cfg.recipient_email + " (SMTPS 465)");
                return true;
            }
            catch (Exception ex)
            {
                string detail = ex.Message;
                for (var ie = ex.InnerException; ie != null; ie = ie.InnerException)
                    detail += " | " + ie.Message;
                if (log != null) log("SMTPS 发送失败: " + detail);
                return false;
            }
            finally
            {
                try { if (writer != null) writer.Dispose(); } catch { }
                try { if (reader != null) reader.Dispose(); } catch { }
                try { if (ssl != null) ssl.Dispose(); } catch { }
                try { if (tcp != null) tcp.Close(); } catch { }
            }
        }

        // ================= 587/25：SmtpClient（STARTTLS） =================
        private static bool SendViaSmtpClient(EmailConfig cfg, string subject, string body, Action<string> log)
        {
            var oldCallback = ServicePointManager.ServerCertificateValidationCallback;
            try
            {
                ServicePointManager.ServerCertificateValidationCallback = delegate { return true; };
                using (var client = new SmtpClient(cfg.smtp_server, cfg.smtp_port))
                {
                    client.EnableSsl = cfg.use_ssl;
                    client.DeliveryMethod = SmtpDeliveryMethod.Network;
                    client.Credentials = new NetworkCredential(cfg.sender_email, cfg.sender_password);
                    client.Timeout = 25000;
                    using (var msg = new MailMessage(cfg.sender_email, cfg.recipient_email))
                    {
                        msg.Subject = subject;
                        msg.SubjectEncoding = Encoding.UTF8;
                        msg.Body = body;
                        msg.BodyEncoding = Encoding.UTF8;
                        msg.IsBodyHtml = true;
                        client.Send(msg);
                    }
                }
                if (log != null) log("邮件发送成功 -> " + cfg.recipient_email + " (SmtpClient " + cfg.smtp_port + ")");
                return true;
            }
            catch (Exception ex)
            {
                if (log != null) log("SmtpClient 发送失败: " + ex.Message);
                return false;
            }
            finally
            {
                ServicePointManager.ServerCertificateValidationCallback = oldCallback;
            }
        }

        // ================= SMTP 协议辅助 =================
        private static void SendLine(StreamWriter w, string line)
        {
            w.Write(line);
            w.Write("\r\n");
        }

        /// <summary>读取 SMTP 响应（支持多行：以 "NNN-" 续行，"NNN " 结束），校验首三位状态码</summary>
        private static void Expect(StreamReader r, int expectedCode, string step)
        {
            string resp = ReadResponse(r);
            int code;
            if (resp.Length < 3 || !int.TryParse(resp.Substring(0, 3), out code) || code != expectedCode)
                throw new Exception(step + " 失败: " + resp);
        }

        private static string ReadResponse(StreamReader r)
        {
            var sb = new StringBuilder();
            string line;
            do
            {
                line = r.ReadLine();
                if (line == null) break;
                if (sb.Length > 0) sb.Append("\r\n");
                sb.Append(line);
            }
            while (line.Length >= 4 && line[3] == '-');
            return sb.ToString();
        }

        /// <summary>将 base64 正文按 76 字符折行（RFC 2045）</summary>
        private static string WrapBase64(string b64)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < b64.Length; i += 76)
            {
                int len = Math.Min(76, b64.Length - i);
                sb.Append(b64, i, len).Append("\r\n");
            }
            return sb.ToString().TrimEnd('\r', '\n');
        }
    }
}
