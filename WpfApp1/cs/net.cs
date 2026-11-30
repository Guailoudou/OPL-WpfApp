using System;
using System.Collections.Generic;
using System.Net.Http;
using Newtonsoft.Json;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Security.Cryptography;
using OPL_WpfApp.Utils;
using System.IO;
using System.Windows.Controls;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;

namespace userdata
{
    internal class Net
    {
        private static readonly int pvn = 81;//协议版本号
        public static int Getpvn()
        {
            return pvn;
        }
        public static bool ismirror = false;
        public async Task Getthank(TextBox text)
        {
            Logger.Log($"[信息]开始赞助列表...");
            string url = "https://file.gldhn.top/file/json/thank.json";
            //if(ismirror)url = Getmirror(url);
            HttpClient httpClient = new HttpClient();
            try
            {
                // 发起GET请求

                HttpResponseMessage response = await httpClient.GetAsync(url);

                // 检查响应状态是否成功
                if (response.IsSuccessStatusCode)
                {
                    // 获取响应内容的字符串形式
                    //string isgitee = ismirror ? "gitee镜像" : "";
                    Logger.Log($"[提示]获取充电/发电列表成功");
                    string contentString = await response.Content.ReadAsStringAsync();
                    var lists = JsonConvert.DeserializeObject<thanklist>(contentString);
                    string info = "afdian.com/@guailoudou\n|用户名|金额|\n";
                    foreach(thank item in lists.list)
                    {
                        info += $"|{item.name}|{item.num}|\n"; 
                    }
                    text.Text = info;

                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[错误]请求{url}过程中发生错误：{ex.Message}");
                text.Text = "获取失败";
                //if (ismirror)
                //{
                //    ismirror = false;
                //    await Getthank(text);
                //}
            }
        }
        public async Task<List<notice>> Getnotice(ItemsControl list)
        {
            Logger.Log($"[信息]开始获取公告...");
            string url = "https://file.gldhn.top/file/json/notice.json";
            if (ismirror)url = Getmirror(url);
            HttpClient httpClient = new HttpClient();
            try
            {
                // 发起GET请求

                HttpResponseMessage response = await httpClient.GetAsync(url);

                // 检查响应状态是否成功
                if (response.IsSuccessStatusCode)
                {
                    // 获取响应内容的字符串形式
                    //string isgitee = ismirror ? "gitee镜像" : "";
                    Logger.Log($"[提示]获取公告成功");
                    string contentString = await response.Content.ReadAsStringAsync();
                    var notices = JsonConvert.DeserializeObject<noticejson>(contentString);
                    list.ItemsSource = notices.notices.AsEnumerable().Reverse();
                    return notices.notices;

                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[错误]请求{url}过程中发生错误：{ex.Message}");
                list.ItemsSource = new[] { new notice { title = "公告获取失败", content = "请检查网络连接后重启应用。" } };
                if (!ismirror)
                {
                    ismirror = true;
                    return await Getnotice(list);
                }
            }
            return null;
        }
        public async Task Getisp(string ip)
        {
            string url = "https://cn.apihz.cn/api/ip/chaapi.php?id=10001875&key=dddd7577f7f5ea74a29854ab11bbea0a&ip=" + ip;
            //string url = "https://uapis.cn/api/ipinfo?ip=" + ip;
            string isp = "";
            set set = new set();
            foreach(ispinfo item in set.settings.ispinfos)
            {
                if(item.ip == ip)
                {
                    isp = item.isp;
                    ispinfomassage(isp, set.settings.ispwarning,"缓存");
                    return;
                }
            }
            HttpClient httpClient = new HttpClient();
            try
            {
                // 发起GET请求

                HttpResponseMessage response = await httpClient.GetAsync(url);

                // 检查响应状态是否成功
                if (response.IsSuccessStatusCode)
                {
                    string contentString = await response.Content.ReadAsStringAsync();
                    var ipinfo = JsonConvert.DeserializeObject<ipinfo>(contentString);
                    if(ipinfo.code == 200)
                    {
                        isp = ipinfo.isp;
                        // Do not overwrite settings changed while the lookup was in flight.
                        set.Read();
                        set.settings.ispinfos.Add(new ispinfo() { ip = ip, isp = isp });
                        set.Write();
                        ispinfomassage(isp, set.settings.ispwarning, "apihz");
                    }
                    else
                    {
                        Logger.Log($"[错误]获取{ip}的运营商信息失败 {ipinfo.code}");
                    }
                    

                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[错误]请求{url}过程中发生错误：{ex.Message}");
            }
        }
        public static string CalculateMD5Hash(string filePath)
        {
            try
            {
                using (var md5 = MD5.Create())
                {
                    using (var stream = File.OpenRead(filePath))
                    {
                        var hashBytes = md5.ComputeHash(stream);
                        // Convert the byte array to hexadecimal string
                        StringBuilder sb = new StringBuilder();
                        for (int i = 0; i < hashBytes.Length; i++)
                        {
                            sb.Append(hashBytes[i].ToString("x2"));
                        }
                        return sb.ToString();
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error computing MD5: {ex.Message}");
                return null;
            }
        }
        private void ispinfomassage(string isp,bool ispwarning,string msg)
        {
            Logger.Log($"[提示]经检测你的网络运营商为：{isp} --数据来源：{msg}");
            if (!isp.Contains("电信") && !isp.Contains("联通") && !isp.Contains("移动"))
            {
                if (ispwarning)
                    MessageBox.Show($"检测到你的网络运营商为非电信、联通、移动，你的运营商为{isp}，可能为二级运营商，二级运营商连接或被连接可能受阻，或长时间无法成功连接。如果你不在国内或为其他一级运营商（国内仅这3家为一级运营商），你可以在设置关闭运营商检测提醒。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        public static string Getmirror(string originalUrl)
        {
            string originalPrefix = "https://file.gldhn.top/";
            string targetPrefix = "https://gitee.com/guailoudou/urlfile/raw/main/";

            // 检查原URL是否包含需要替换的前缀
            if (originalUrl.StartsWith(originalPrefix) && ismirror)
            {
                // 替换前缀
                string convertedUrl = targetPrefix + originalUrl.Substring(originalPrefix.Length);
                return convertedUrl;
            }
            else
            {
                // 如果不匹配，则返回原URL
                return originalUrl;
            }
        }
    }
    public class thanklist
    {
        public List<thank> list { get; set; }
    }
    public class thank
    {
        public string name {  get; set; }
        public string num { get; set; }
    }
    public class ipinfo //https://uapis.cn/api/ipinfo
    {
        public int code { get; set; }
        public string ip { get; set; }
        public string isp { get; set; }
    }
    public class noticejson
    {
        public List<notice> notices { get; set; }
    }
    public class notice
    {
        public string title { get; set; }
        public string content { get; set; }
        public string time { get; set; }
    }
}
