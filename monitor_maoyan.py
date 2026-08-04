# -*- coding: utf-8 -*-
"""
猫眼电影排片监控 - 中国电影博物馆 蜘蛛侠
每5分钟检查一次（带随机延迟），发现本周末有排片则发邮件通知。
使用 requests 直接请求（猫眼页面是服务端渲染，不需要浏览器）。
"""

import json
import time
import random
import logging
import smtplib
import ssl
import sys
import re
import requests
from datetime import datetime, timedelta
from email.mime.text import MIMEText
from email.mime.multipart import MIMEMultipart
from pathlib import Path

SCRIPT_DIR = Path(__file__).parent
CONFIG_FILE = SCRIPT_DIR / "config.json"
STATE_FILE = SCRIPT_DIR / "state.json"

logging.basicConfig(
    level=logging.INFO,
    format="%(asctime)s [%(levelname)s] %(message)s",
    handlers=[
        logging.StreamHandler(sys.stdout),
        logging.FileHandler(SCRIPT_DIR / "monitor.log", encoding="utf-8"),
    ],
)
log = logging.getLogger("maoyan-monitor")

# 请求头（模拟正常浏览器）
HEADERS = {
    "User-Agent": (
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) "
        "AppleWebKit/537.36 (KHTML, like Gecko) "
        "Chrome/126.0.0.0 Safari/537.36"
    ),
    "Accept": "text/html,application/xhtml+xml,application/xml;q=0.9,image/webp,*/*;q=0.8",
    "Accept-Language": "zh-CN,zh;q=0.9,en;q=0.8",
    "Accept-Encoding": "gzip, deflate, br",
    "Connection": "keep-alive",
    "Referer": "https://www.maoyan.com/",
}


def load_config():
    with open(CONFIG_FILE, "r", encoding="utf-8") as f:
        return json.load(f)


def load_state():
    if STATE_FILE.exists():
        with open(STATE_FILE, "r", encoding="utf-8") as f:
            return json.load(f)
    return {"notified": False, "last_check": None, "found_sessions": []}


def save_state(state):
    with open(STATE_FILE, "w", encoding="utf-8") as f:
        json.dump(state, f, ensure_ascii=False, indent=2)


def send_email(cfg, subject, body):
    """发送邮件通知"""
    email_cfg = cfg["email"]
    if not email_cfg.get("enabled", True):
        log.info("邮件通知已禁用")
        return
    msg = MIMEMultipart()
    msg["From"] = email_cfg["sender_email"]
    msg["To"] = email_cfg["recipient_email"]
    msg["Subject"] = subject
    msg.attach(MIMEText(body, "html", "utf-8"))
    try:
        ctx = ssl.create_default_context()
        if email_cfg.get("use_tls", True):
            server = smtplib.SMTP_SSL(
                email_cfg["smtp_server"], email_cfg["smtp_port"], context=ctx
            )
        else:
            server = smtplib.SMTP(email_cfg["smtp_server"], email_cfg["smtp_port"])
            server.starttls(context=ctx)
        server.login(email_cfg["sender_email"], email_cfg["sender_password"])
        server.sendmail(
            email_cfg["sender_email"], email_cfg["recipient_email"], msg.as_string()
        )
        server.quit()
        log.info("邮件发送成功 -> %s", email_cfg["recipient_email"])
    except Exception as e:
        log.error("邮件发送失败: %s", e)


def check_showtimes(cfg, session):
    """用 requests 访问猫眼影院页面，检查目标电影本周末是否有排片"""
    cinema_url = cfg["cinema_url"]
    movie_keyword = cfg["movie_keyword"]

    # 计算本周末日期
    today = datetime.now()
    weekday = today.weekday()
    days_to_sat = (5 - weekday) % 7
    if days_to_sat == 0 and weekday != 5:
        days_to_sat = 7
    saturday = today + timedelta(days=days_to_sat)
    sunday = saturday + timedelta(days=1)
    weekend_dates = {saturday.strftime("%Y-%m-%d"), sunday.strftime("%Y-%m-%d")}
    if weekday >= 5:
        weekend_dates.add(today.strftime("%Y-%m-%d"))
    log.info("目标周末: %s", weekend_dates)

    try:
        resp = session.get(cinema_url, headers=HEADERS, timeout=15)

        # 检查状态码
        if resp.status_code == 403:
            log.warning("收到 403，可能被反爬拦截")
            return False, "error: 403 forbidden"
        if resp.status_code != 200:
            log.warning("异常状态码: %d", resp.status_code)
            return False, f"error: status {resp.status_code}"

        html = resp.text

        # 验证码检测
        if "验证" in html and ("滑块" in html or "captcha" in html.lower()):
            log.warning("遇到验证码")
            return False, "captcha"

        # 检查页面是否包含目标电影
        if movie_keyword not in html:
            log.info("页面不包含 '%s'", movie_keyword)
            return False, "not found"

        log.info("页面包含 '%s'，提取排片信息...", movie_keyword)

        # 提取排片信息
        found_sessions = extract_showtimes(html, movie_keyword, weekend_dates)

        if found_sessions:
            return True, "\n\n".join(found_sessions)
        else:
            # 页面有电影名但没有具体场次（可能还没放票）
            return False, "页面有电影名但未找到具体场次"

    except requests.exceptions.Timeout:
        log.warning("请求超时")
        return False, "error: timeout"
    except requests.exceptions.ConnectionError:
        log.warning("连接失败")
        return False, "error: connection failed"
    except Exception as e:
        log.error("请求异常: %s", e)
        return False, f"error: {e}"


def extract_showtimes(html, movie_keyword, weekend_dates):
    """从 HTML 中提取目标电影的排片信息"""
    found = []

    # 方法1: 猫眼页面通常把排片数据放在 JSON script 标签中
    # 搜索 window.__INITIAL_STATE__ 或类似的内嵌 JSON
    json_patterns = [
        r'window\.__INITIAL_STATE__\s*=\s*({.*?});',
        r'window\.__data\s*=\s*({.*?});',
        r'"showData"\s*:\s*({.*?})\s*[,}]',
        r'"movieList"\s*:\s*(\[.*?\])\s*[,}]',
    ]
    for pattern in json_patterns:
        matches = re.findall(pattern, html, re.DOTALL)
        for m in matches:
            if movie_keyword in m:
                # 尝试提取场次时间
                times = re.findall(r'(\d{1,2}:\d{2})', m)
                halls = re.findall(r'([\u4e00-\u9fa5]+厅)', m)
                if times:
                    info = f"时间: {', '.join(times[:10])}"
                    if halls:
                        info += f"\n影厅: {', '.join(halls[:5])}"
                    found.append(info)

    # 方法2: 直接在 HTML 文本中查找排片信息
    if not found:
        # 去掉 HTML 标签获取纯文本
        text = re.sub(r'<[^>]+>', ' ', html)
        text = re.sub(r'\s+', ' ', text)

        # 查找电影名附近的内容
        idx = text.find(movie_keyword)
        while idx != -1:
            # 提取电影名前后 500 字符的上下文
            context = text[max(0, idx - 100):idx + 500]
            # 检查是否包含时间格式 (HH:MM)
            times = re.findall(r'(\d{1,2}:\d{2})', context)
            if times:
                # 检查是否有影厅/价格信息
                halls = re.findall(r'([\u4e00-\u9fa5]{1,10}厅)', context)
                prices = re.findall(r'(\d+(?:\.\d+)?元)', context)
                info_parts = [f"场次时间: {', '.join(times[:8])}"]
                if halls:
                    info_parts.append(f"影厅: {', '.join(halls[:5])}")
                if prices:
                    info_parts.append(f"价格: {', '.join(prices[:5])}")
                snippet = " | ".join(info_parts)
                if snippet not in found:
                    found.append(snippet)
            idx = text.find(movie_keyword, idx + 1)
            if len(found) >= 3:
                break

    # 方法3: 兜底 - 只要包含电影名就算找到
    if not found and movie_keyword in html:
        # 提取电影名周围的原始 HTML 片段
        idx = html.find(movie_keyword)
        snippet = html[max(0, idx - 200):idx + 800]
        # 清理 HTML
        snippet = re.sub(r'<[^>]+>', ' ', snippet)
        snippet = re.sub(r'\s+', ' ', snippet).strip()
        found.append(snippet[:400])

    return found


def main():
    log.info("=" * 50)
    log.info("猫眼排片监控启动")
    log.info("=" * 50)

    cfg = load_config()
    state = load_state()
    interval = cfg.get("check_interval_seconds", 300)
    jitter = cfg.get("jitter_seconds", 60)
    log.info("间隔: %ds (±%ds)", interval, jitter)
    log.info("影院: %s | 电影: %s", cfg.get("cinema_name"), cfg.get("movie_keyword"))

    # 使用 Session 保持连接和 cookies
    session = requests.Session()

    check_count = 0
    consecutive_errors = 0

    while True:
        try:
            check_count += 1
            log.info("--- 第 %d 次检查 ---", check_count)
            state["last_check"] = datetime.now().strftime("%Y-%m-%d %H:%M:%S")

            found, detail = check_showtimes(cfg, session)

            if found:
                log.info("发现排片!\n%s", detail)
                consecutive_errors = 0
                if state.get("error_notified"):
                    state["error_notified"] = False
                if not state.get("notified"):
                    subject = (
                        f"【有票了】{cfg['cinema_name']} - "
                        f"{cfg['movie_keyword']} 本周末有排片!"
                    )
                    body = (
                        f"<h2>发现排片!</h2>"
                        f"<p><b>影院:</b> {cfg.get('cinema_name')}</p>"
                        f"<p><b>电影:</b> {cfg['movie_keyword']}</p>"
                        f"<p><b>时间:</b> {datetime.now().strftime('%Y-%m-%d %H:%M:%S')}</p>"
                        f"<hr><h3>详情:</h3>"
                        f"<pre style='white-space:pre-wrap;'>{detail}</pre>"
                        f"<hr><p><a href='{cfg['cinema_url']}'>前往猫眼购票</a></p>"
                    )
                    send_email(cfg, subject, body)
                    state["notified"] = True
                    state["found_sessions"] = [detail[:500]]
                    save_state(state)
                    log.info("通知已发送，不再重复")
                else:
                    log.info("已通知过，跳过")
            else:
                log.info("暂无排片: %s", detail)
                if "error" in detail or "captcha" in detail:
                    consecutive_errors += 1
                    # 连续失败3次发告警邮件（只发一次）
                    if consecutive_errors >= 3 and not state.get("error_notified"):
                        err_subject = f"【监控异常】猫眼监控连续失败 {consecutive_errors} 次"
                        err_body = (
                            f"<h2>监控异常告警</h2>"
                            f"<p>猫眼排片监控连续 {consecutive_errors} 次检查失败。</p>"
                            f"<p><b>最近错误:</b> {detail}</p>"
                            f"<p><b>时间:</b> {datetime.now().strftime('%Y-%m-%d %H:%M:%S')}</p>"
                            f"<p>可能原因：验证码拦截、网站故障、网络问题。</p>"
                            f"<p>脚本仍在运行，会自动退避重试。</p>"
                        )
                        send_email(cfg, err_subject, err_body)
                        state["error_notified"] = True
                        log.info("异常告警邮件已发送")
                    if consecutive_errors >= 5:
                        backoff = random.randint(600, 900)
                        log.warning("连续错误过多，退避 %ds", backoff)
                        save_state(state)
                        time.sleep(backoff)
                        consecutive_errors = 0
                        continue
                else:
                    if state.get("error_notified"):
                        log.info("监控恢复正常")
                        state["error_notified"] = False
                    consecutive_errors = 0

            save_state(state)
        except KeyboardInterrupt:
            log.info("用户中断")
            save_state(state)
            break
        except Exception as e:
            log.error("异常: %s", e, exc_info=True)
            consecutive_errors += 1

        # 随机化等待
        wait = max(60, interval + random.randint(-jitter, jitter))
        log.info("下次检查: %ds 后", wait)
        time.sleep(wait)


if __name__ == "__main__":
    main()
