using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace MaoyanMonitor
{
    /// <summary>单次检查结果</summary>
    public class CheckResult
    {
        public bool Found { get; set; }
        public string Detail { get; set; }
        public bool IsError { get; set; }

        public CheckResult(bool found, string detail, bool isError = false)
        {
            Found = found;
            Detail = detail;
            IsError = isError;
        }
    }

    /// <summary>
    /// 猫眼页面排片解析器。
    /// 核心逻辑：在目标电影的排片区块中查找 date-item 日期标签，
    /// 只有目标日期出现在标签里才判定为有排片。
    /// </summary>
    public static class ShowtimeParser
    {
        /// <summary>
        /// 检查目标电影在指定日期是否有排片。
        /// </summary>
        /// <param name="html">页面 HTML</param>
        /// <param name="movieKeyword">电影名关键字</param>
        /// <param name="targetDates">目标日期列表</param>
        public static CheckResult Check(string html, string movieKeyword, List<DateTime> targetDates)
        {
            // 验证码检测
            if (html.Contains("验证") &&
                (html.Contains("滑块") || html.IndexOf("captcha", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return new CheckResult(false, "captcha", true);
            }

            // 页面是否包含目标电影
            if (!html.Contains(movieKeyword))
            {
                return new CheckResult(false, "页面不包含 '" + movieKeyword + "'（可能尚未排入影院）");
            }

            // 查找目标电影的排片区块（movie-name 标题所在的 show-list 区块）
            // 注意：不能用 html.IndexOf(movieKeyword) 定位——页面顶部海报条的 img alt
            // 也包含电影名，会导致定位到别的电影的排片区块
            string region = ExtractMovieRegion(html, movieKeyword);
            if (region == null)
            {
                return new CheckResult(false,
                    "'" + movieKeyword + "' 不在影院排片列表中（可能尚未排入）");
            }

            // 将目标日期转为页面格式 "M月D"（如 "8月8"）
            var targetMd = new HashSet<string>();
            foreach (var d in targetDates)
                targetMd.Add(d.Month + "月" + d.Day);

            // 在该电影自己的区块中匹配日期
            var found = ExtractShowtimesForDates(region, targetMd);
            if (found.Count > 0)
            {
                return new CheckResult(true, string.Join("\n\n", found));
            }

            // 未匹配：列出当前可用日期
            var available = ExtractAvailableDates(region);
            if (available.Count > 0)
            {
                return new CheckResult(false,
                    "有排片但非目标日期(当前: " + string.Join(", ", available) + ")");
            }
            return new CheckResult(false, "电影在列表中但无任何排片日期");
        }

        /// <summary>
        /// 定位目标电影的排片区块：遍历所有 movie-name 标题，找到名称包含关键字的那个，
        /// 返回从该标题到下一个电影标题之间的 HTML（即该电影完整的 show-list 区块）。
        /// </summary>
        private static string ExtractMovieRegion(string html, string movieKeyword)
        {
            var matches = Regex.Matches(html,
                "<h2 class=\"movie-name\"[^>]*>(.*?)</h2>", RegexOptions.Singleline);
            for (int i = 0; i < matches.Count; i++)
            {
                string name = StripTags(matches[i].Groups[1].Value).Trim();
                if (!name.Contains(movieKeyword)) continue;

                int start = matches[i].Index;
                int end = (i + 1 < matches.Count)
                    ? matches[i + 1].Index
                    : Math.Min(html.Length, start + 50000);
                return html.Substring(start, end - start);
            }
            return null;
        }

        /// <summary>解析影院名称（页面 <h1> 标签，回退到 <title>）</summary>
        public static string ParseCinemaName(string html)
        {
            var h1 = Regex.Match(html, "<h1[^>]*>(.*?)</h1>", RegexOptions.Singleline);
            if (h1.Success)
            {
                string name = StripTags(h1.Groups[1].Value).Trim();
                if (name.Length > 0) return name;
            }
            var title = Regex.Match(html, "<title>(.*?)</title>", RegexOptions.Singleline);
            if (title.Success)
            {
                string t = StripTags(title.Groups[1].Value).Trim();
                int idx = t.IndexOf('_');
                if (idx > 0) t = t.Substring(0, idx).Trim();
                if (t.Length > 0) return t;
            }
            return null;
        }

        /// <summary>解析该影院当前排片的电影列表（movie-name 标签，去重）</summary>
        public static List<string> ParseMovieList(string html)
        {
            var movies = new List<string>();
            var matches = Regex.Matches(html, "class=\"movie-name\"[^>]*>(.*?)</h2>", RegexOptions.Singleline);
            foreach (Match m in matches)
            {
                string name = StripTags(m.Groups[1].Value).Trim();
                if (name.Length > 0 && !movies.Contains(name)) movies.Add(name);
            }
            return movies;
        }

        /// <summary>提取目标电影当前有哪些排片日期标签（region 已是该电影自己的区块）</summary>
        private static List<string> ExtractAvailableDates(string region)
        {
            var dates = new List<string>();
            var dateSection = Regex.Match(region, "class=\"show-date\">(.*?)</div>", RegexOptions.Singleline);
            if (!dateSection.Success) return dates;

            var items = Regex.Matches(dateSection.Groups[1].Value,
                "class=\"date-item[^\"]*\"[^>]*>(.*?)</span>", RegexOptions.Singleline);
            foreach (Match item in items)
            {
                string clean = StripTags(item.Groups[1].Value).Trim();
                if (clean.Length > 0) dates.Add(clean);
            }
            return dates;
        }

        /// <summary>检查 date-item 是否包含目标日期，有则提取场次详情（region 已是该电影自己的区块）</summary>
        private static List<string> ExtractShowtimesForDates(string region, HashSet<string> targetMd)
        {
            var found = new List<string>();
            var dateSection = Regex.Match(region, "class=\"show-date\">(.*?)</div>", RegexOptions.Singleline);
            if (!dateSection.Success) return found;

            var items = Regex.Matches(dateSection.Groups[1].Value,
                "class=\"date-item[^\"]*\"[^>]*>(.*?)</span>", RegexOptions.Singleline);

            var matchedDates = new List<string>();
            foreach (Match item in items)
            {
                string clean = StripTags(item.Groups[1].Value).Trim();
                foreach (string tmd in targetMd)
                {
                    if (clean.Contains(tmd))
                    {
                        matchedDates.Add(clean);
                        break;
                    }
                }
            }

            if (matchedDates.Count == 0) return found;

            // 有目标日期，提取排片表格中的场次
            var tables = Regex.Matches(region, "<table class=\"plist\">(.*?)</table>", RegexOptions.Singleline);
            foreach (Match table in tables)
            {
                var rows = Regex.Matches(table.Groups[1].Value, "<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline);
                foreach (Match row in rows)
                {
                    string rowHtml = row.Groups[1].Value;
                    var begin = Regex.Match(rowHtml, "class=\"begin-time\">(.*?)</span>");
                    if (!begin.Success) continue;

                    var parts = new List<string>();
                    parts.Add("开场: " + begin.Groups[1].Value.Trim());

                    var end = Regex.Match(rowHtml, "class=\"end-time\">(.*?)</span>");
                    if (end.Success) parts.Add("散场: " + StripTags(end.Groups[1].Value).Trim());

                    var lang = Regex.Match(rowHtml, "class=\"lang\">(.*?)</span>");
                    if (lang.Success) parts.Add("版本: " + lang.Groups[1].Value.Trim());

                    var hall = Regex.Match(rowHtml, "class=\"hall\">(.*?)</span>");
                    if (hall.Success) parts.Add("影厅: " + hall.Groups[1].Value.Trim());

                    found.Add(string.Join(" | ", parts));
                }
            }

            if (found.Count == 0)
            {
                found.Add("目标日期有排片: " + string.Join(", ", matchedDates));
            }
            return found;
        }

        /// <summary>去除 HTML 标签</summary>
        private static string StripTags(string html)
        {
            return Regex.Replace(html, "<[^>]+>", "");
        }
    }
}
