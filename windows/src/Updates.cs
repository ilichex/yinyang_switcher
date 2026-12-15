using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace YinYang
{
    internal static class Updates
    {
        private const string Api = "https://api.github.com/repos/ilichex/yinyang_switcher/releases?per_page=30";
        private const string Prefix = "https://github.com/ilichex/yinyang_switcher/releases/tag/windows-v";
        private const int Limit = 1024 * 1024;

        internal static Version Find(string json)
        {
            var parser = new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 12 };
            var list = parser.Deserialize<Dictionary<string, object>[]>(json);
            Version newest = null;
            foreach (var r in list ?? new Dictionary<string, object>[0])
            {
                object raw, draft, prerelease;
                if (r == null || !r.TryGetValue("tag_name", out raw) || !(raw is string) ||
                    !r.TryGetValue("draft", out draft) || !false.Equals(draft) ||
                    !r.TryGetValue("prerelease", out prerelease) || !false.Equals(prerelease)) continue;
                string tag = (string)raw;
                if (!Regex.IsMatch(tag, @"\Awindows-v[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}\z", RegexOptions.CultureInvariant)) continue;
                Version version;
                if (Version.TryParse(tag.Substring(9), out version) && (newest == null || version > newest))
                    newest = version;
            }
            return newest;
        }

        internal static Version Fetch()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(Api);
            req.Timeout = 5000;
            req.ReadWriteTimeout = 5000;
            req.AllowAutoRedirect = false;
            req.UserAgent = "YinYang-Windows";
            req.Accept = "application/vnd.github+json";
            using (var res = (HttpWebResponse)req.GetResponse())
            using (var input = res.GetResponseStream())
            using (var output = new MemoryStream())
            {
                if (res.StatusCode != HttpStatusCode.OK || input == null || res.ContentLength > Limit)
                    throw new InvalidDataException("Нет списка релизов GitHub.");
                var bytes = new byte[8192];
                int n;
                while ((n = input.Read(bytes, 0, bytes.Length)) != 0)
                {
                    if (output.Length + n > Limit) throw new InvalidDataException("Ответ GitHub слишком большой.");
                    output.Write(bytes, 0, n);
                }
                return Find(Encoding.UTF8.GetString(output.ToArray()));
            }
        }

        internal static string Page(Version version)
        {
            return Prefix + version.ToString(3);
        }
    }
}
