using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using OPL_WpfApp.Utils;

namespace userdata
{
    /// <summary>
    /// TCP 隧道保活客户端（后台线程建连与发送，避免阻塞 UI 线程）
    /// </summary>
    public class TcpClientWithKeepAlive : IDisposable
    {
        private const int KEEP_ALIVE_INTERVAL_MS = 1000;
        private readonly string _ipAddress;
        private readonly int _port;
        private readonly object _sync = new object();
        private readonly ManualResetEventSlim _stopSignal = new ManualResetEventSlim(false);
        private Socket _client;
        private Thread _keepAliveThread;
        private volatile bool _stopped;

        public TcpClientWithKeepAlive(string ipAddress, int port)
        {
            _ipAddress = ipAddress;
            _port = port;
            _keepAliveThread = new Thread(RunKeepAliveLoop)
            {
                IsBackground = true,
                Name = $"OPL-TcpKeepAlive-{port}"
            };
            _keepAliveThread.Start();
        }

        private void RunKeepAliveLoop()
        {
            Socket socket = null;
            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                lock (_sync)
                {
                    if (_stopped)
                    {
                        socket.Dispose();
                        return;
                    }
                    _client = socket;
                }

                IPEndPoint endPoint = new IPEndPoint(IPAddress.Parse(_ipAddress), _port);
                socket.Connect(endPoint);
                if (_stopped)
                    return;

                Logger.Log($"[提示]TCP Connected to {_ipAddress}:{_port} 开启隧道保活");

                byte[] buffer = Encoding.ASCII.GetBytes("\x00");
                while (!_stopped)
                {
                    if (!socket.Connected)
                        break;

                    try
                    {
                        socket.Send(buffer);
                    }
                    catch (SocketException)
                    {
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }

                    if (_stopSignal.Wait(KEEP_ALIVE_INTERVAL_MS))
                        break;
                }
            }
            catch (SocketException se)
            {
                if (!_stopped)
                    Logger.Log($"[提示]隧道保活连接结束 ({_ipAddress}:{_port}): {se.Message}");
            }
            catch (ObjectDisposedException)
            {
                // 正常关闭时忽略
            }
            finally
            {
                CloseSocket(socket);
            }
        }

        public void StopSendingKeepAlive()
        {
            if (_stopped)
                return;

            _stopped = true;
            _stopSignal.Set();

            Socket socket;
            lock (_sync)
            {
                socket = _client;
                _client = null;
            }

            CloseSocket(socket);
        }

        private static void CloseSocket(Socket socket)
        {
            if (socket == null)
                return;

            try
            {
                if (socket.Connected)
                    socket.Shutdown(SocketShutdown.Both);
            }
            catch { }

            try
            {
                socket.Close();
            }
            catch { }
        }

        public void Dispose()
        {
            StopSendingKeepAlive();
            _stopSignal.Dispose();
        }
    }

    /// <summary>
    /// UDP 隧道保活客户端
    /// </summary>
    public class UdpClientKeepAlive : IDisposable
    {
        private const int KEEP_ALIVE_INTERVAL_SEC = 1;
        private readonly UdpClient _udpClient;
        private Timer _keepAliveTimer;
        private volatile bool _stopped;

        public UdpClientKeepAlive(string ipAddress, int port)
        {
            _udpClient = new UdpClient();
            try
            {
                IPEndPoint remoteEP = new IPEndPoint(IPAddress.Parse(ipAddress), port);
                Logger.Log($"[提示]UDP Connected to {ipAddress}:{port} 开启隧道保活");
                StartSendingKeepAlive(remoteEP);
            }
            catch (Exception ex)
            {
                Logger.Log($"Error: {ex.Message}");
            }
        }

        private void StartSendingKeepAlive(IPEndPoint remoteEP)
        {
            byte[] buffer = Encoding.ASCII.GetBytes("\x00");
            _keepAliveTimer = new Timer((state) =>
            {
                if (_stopped) return;
                try
                {
                    _udpClient.Send(buffer, buffer.Length, remoteEP);
                }
                catch { }
            }, null, TimeSpan.Zero, TimeSpan.FromSeconds(KEEP_ALIVE_INTERVAL_SEC));
        }

        public void StopSendingKeepAlive()
        {
            _stopped = true;
            _keepAliveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            _keepAliveTimer?.Dispose();
            _udpClient?.Close();
        }

        public void Dispose() => StopSendingKeepAlive();
    }
}
