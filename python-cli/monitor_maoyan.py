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
    """发送邮件通知，成功返回 True，失败返回 False"""
    email_cfg = cfg["email"]
    if not email_cfg.get("enabled", True):
        log.info("邮件通知已禁用")
        return False
    msg = MIMEMultipart()
    msg["From"] = email_cfg["sender_email"]
    msg["To"] = email_cfg["recipient_email"]
    msg["Subject"] = subject
    msg.attach(MIMEText(body, "html", "utf-8"))

    # 策略1: 用 certifi 证书包; 策略2: 跳过验证(仅个人脚本兜底)
    ssl_strategies = []
    try:
        import certifi
        ssl_strategies.append(("certifi", certifi.where()))
    except ImportError:
        pass
    ssl_strategies.append(("default", None))
    ssl_strategies.append(("no_verify", "skip"))

    for strategy_name, ca_path in ssl_strategies:
        try:
            ctx = ssl.create_default_context()
            if strategy_name == "certifi" and ca_path:
                ctx.load_verify_locations(ca_path)
            elif strategy_name == "no_verify":
                ctx.check_hostname = False
                ctx.verify_mode = ssl.CERT_NONE
                log.info("兜底: 跳过证书验证")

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
            log.info("邮件发送成功 (%s) -> %s", strategy_name, email_cfg["recipient_email"])
            return True
        except Exception as e:
            log.warning("SSL策略[%s]失败: %s", strategy_name, e)
            continue
    log.error("邮件发送失败: 所有SSL策略均失败")
    return False


def check_showtimes(cfg, session):
    """检查目标电影在指定日期是否有排片"""
    cinema_url = cfg["cinema_url"]
    movie_keyword = cfg["movie_keyword"]

    # 目标日期
    target_dates = cfg.get("target_dates")
    if target_dates:
        weekend_dates = set(target_dates)
    else:
        from datetime import timedelta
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
    log.info("目标日期: %s", weekend_dates)

    # 将目标日期转为页面格式 "M月D" (如 "8月8", "8月9")
    target_md = set()
    for d in weekend_dates:
        parts = d.split("-")
        target_md.add(f"{int(parts[1])}月{int(parts[2])}")
    log.info("页面日期格式: %s", target_md)

    try:
        resp = session.get(cinema_url, headers=HEADERS, timeout=15)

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
            log.info("页面不包含 '%s'（可能尚未排入影院）", movie_keyword)
            return False, "not found"

        log.info("页面包含 '%s'，检查目标日期排片...", movie_keyword)

        # 核心逻辑：找到蜘蛛侠的排片区块，检查 date-item 中是否有目标日期
        found_sessions = extract_showtimes_for_dates(html, movie_keyword, target_md)

        if found_sessions:
            return True, "\n\n".join(found_sessions)
        else:
            # 列出当前有哪些日期
            available = extract_available_dates(html, movie_keyword)
            if available:
                log.info("当前排片日期: %s（目标日期不在其中）", available)
                return False, f"有排片但非目标日期(当前: {', '.join(available)})"
            else:
                log.info("该电影暂无任何排片日期")
                return False, "电影在列表中但无任何排片"

    except requests.exceptions.Timeout:
        log.warning("请求超时")
        return False, "error: timeout"
    except requests.exceptions.ConnectionError:
        log.warning("连接失败")
        return False, "error: connection failed"
    except Exception as e:
        log.error("请求异常: %s", e)
        return False, f"error: {e}"


def extract_available_dates(html, movie_keyword):
    """提取目标电影当前有哪些排片日期"""
    dates = []
    # 找到电影所在的 show-list 区块
    # 页面结构: 每个电影有一个 show-list div，内含 show-date > date-item
    movie_idx = html.find(movie_keyword)
    if movie_idx == -1:
        return dates

    # 从电影名位置往后找 show-date 区块
    search_region = html[movie_idx:movie_idx + 10000]
    date_section = re.search(r'class="show-date">(.*?)</div>', search_region, re.DOTALL)
    if date_section:
        items = re.findall(r'class="date-item[^"]*"[^>]*>(.*?)</span>', date_section.group(1))
        for item in items:
            clean = re.sub(r'<[^>]+>', '', item).strip()
            if clean:
                dates.append(clean)
    return dates


def extract_showtimes_for_dates(html, movie_keyword, target_md):
    """检查目标电影的 date-item 是否包含目标日期，如果有则提取场次"""
    found = []

    movie_idx = html.find(movie_keyword)
    if movie_idx == -1:
        return found

    # 取电影名后面的区域（排片信息跟在电影信息后面）
    search_region = html[movie_idx:movie_idx + 15000]

    # 找 show-date 区块中的 date-item
    date_section = re.search(r'class="show-date">(.*?)</div>', search_region, re.DOTALL)
    if not date_section:
        return found

    date_html = date_section.group(1)
    items = re.findall(r'class="date-item[^"]*"[^>]*>(.*?)</span>', date_html)

    matched_dates = []
    for item in items:
        clean = re.sub(r'<[^>]+>', '', item).strip()
        # clean 格式如 "周六 8月1" 或 "周五 7月31"
        for tmd in target_md:
            if tmd in clean:
                matched_dates.append(clean)
                break

    if not matched_dates:
        return found

    log.info("目标日期匹配! %s", matched_dates)

    # 有目标日期，提取场次详情
    # 找 plist (排片表格)
    tables = re.findall(r'<table class="plist">(.*?)</table>', search_region, re.DOTALL)
    for table in tables:
        rows = re.findall(r'<tr[^>]*>(.*?)</tr>', table, re.DOTALL)
        for row in rows:
            begin = re.search(r'class="begin-time">(.*?)</span>', row)
            end = re.search(r'class="end-time">(.*?)</span>', row)
            lang = re.search(r'class="lang">(.*?)</span>', row)
            hall = re.search(r'class="hall">(.*?)</span>', row)
            if begin:
                parts = [f"开场: {begin.group(1).strip()}"]
                if end:
                    parts.append(f"散场: {re.sub(r'<[^>]+>', '', end.group(1)).strip()}")
                if lang:
                    parts.append(f"版本: {lang.group(1).strip()}")
                if hall:
                    parts.append(f"影厅: {hall.group(1).strip()}")
                found.append(" | ".join(parts))

    if not found:
        # 兜底：至少报告日期匹配了
        found.append(f"目标日期有排片: {', '.join(matched_dates)}")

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
                    email_ok = send_email(cfg, subject, body)
                    if email_ok:
                        state["notified"] = True
                        state["found_sessions"] = [detail[:500]]
                        save_state(state)
                        log.info("通知已发送，不再重复")
                    else:
                        log.warning("邮件未发出，下次检查会重试")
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
