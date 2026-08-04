# -*- coding: utf-8 -*-
"""重写检测逻辑：只有 date-item 中包含目标日期才算有排片"""
import re
import os

target = r"C:\Users\xiaobai\Desktop\maoyan-monitor\monitor_maoyan.py"

with open(target, "r", encoding="utf-8") as f:
    content = f.read()

# 替换 check_showtimes 和 extract_showtimes 函数
old_check_start = 'def check_showtimes(cfg, session):'
old_extract_end = '    return found\n\n\ndef main():'

# 找到两个函数的完整范围
idx_start = content.find(old_check_start)
idx_end = content.find('\ndef main():')

if idx_start == -1 or idx_end == -1:
    print(f"ERROR: cannot find functions. start={idx_start}, end={idx_end}")
    exit(1)

new_functions = '''def check_showtimes(cfg, session):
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
            return True, "\\n\\n".join(found_sessions)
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

'''

# 替换
new_content = content[:idx_start] + new_functions + content[idx_end:]

with open(target, "w", encoding="utf-8") as f:
    f.write(new_content)

print("OK: detection logic rewritten")
