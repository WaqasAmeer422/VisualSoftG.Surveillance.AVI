using ADRcpLib;  //Automatic Data Reader Control Protocol Library
using ADSioLib;  //Automatic Data System Input/Output Library
using Microsoft.Extensions.Hosting;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Threading;
using System.Threading.Tasks;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace VisualSoft.Surveillance.AVI.Api.HostedServices
{
    public class AVIListnerBackgroundService : BackgroundService
    {
        private readonly SioBase _sio = new SioNet(); // for TCP/IP connection 
        private readonly RcpBase _rcp = new RcpBase(); // translator from raw to string
        public string LastTagRead { get; private set; } = "None";
        private const int CONNECTED_STATUS = 0;
        private const int DISCONNECTED_STATUS = 1;
        private const int ACTIVE_MODE_RESPONSE = 2;
        private const int CMD_MODE_RESPONSE = 5;
        private const byte HIGH = 0x01;
        private const byte LOW = 0x00;
        private const byte GPIO = 0x03; 
        // GPIO = 0x04; for internal relay if rfid and 03 for external
        // set the IO output mode on GPIO 4 using demo app.
        // test the rfid relay using  short the  multileeter NO and COM



        private bool _isProcessingTag = false;

        public AVIListnerBackgroundService()
        {
            // 1. Setup events
            _sio.onStatus += SioBase_onStatus; // -= is used to stop listining the eevent when we use it? to avoid memory leak
            _sio.onReceived += SioBase_onReceived;
            _rcp.RxRspParsed += RcpBase_RxRspParsed;
            // OR 
            //_sio.onReceived += (s, e) => _rcp.ReciveBytePkt(e.Data); 

        }
        //why override because we are defining again the method that is already defined in parent class 
        // CancellationToken is used to stop the bkg service rember to clean stop the app and free the port so that when open the app
        // the port will be free otherwise it will give the port error.
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                // 2. Start Connection
                _sio.Connect("192.168.18.150", 49152);

                while (!stoppingToken.IsCancellationRequested)
                {
                    // 3. If connected, send the Identify command 
                    if (_sio.bConnected && !_isProcessingTag)
                    {
                        //Health
                        // await CheckReaderHealthAsync();
                        //_rcp.Address is the address of the reader
                        var pct = new ProtocolPacket(_rcp.Address, RcpBase.RCP_MM_READ_C_UII, RcpBase.RCP_MSG_CMD); //autoScannedpct
                         //var pct = new ProtocolPacket(_rcp.Address, RcpBase.RCP_IR_STRT_AUTO_READ_EX, RcpBase.RCP_MSG_CMD); //SingleReadpct but type is 2 in both cases
                        // 131 is RCP_AP_TIME, 50 is RCP_MSG_GET
                        //var pct1 = new ProtocolPacket(reader.Rcp.Address, RcpBase.RCP_AP_TIME, RcpBase.RCP_MSG_GET);
                        byte[] identfyBytes = pct.ToArray();
                        Debug.WriteLine("identfyBytes Hex: " + BitConverter.ToString(identfyBytes));
                        _sio.Send(identfyBytes);

                    }

                    // Wait 1 second before scanning again
                    await Task.Delay(1000, stoppingToken);
                }
            }
            catch(Exception ex)
            {
                Debug.WriteLine("RFID Error: " + ex.Message);
            }
            finally
            {
                _sio.DisConnect(); // The "Clean up"
                Debug.WriteLine("Disconnected safely.");
            }
        }

        private readonly List<string> _registeredTags = new List<string>
{
            "E200680A0000000000000000",
            "543210005000778899000000",
            "E20000165507013217403D32"
        };

        private void SioBase_onStatus(object sender, StatusEventArgs e)
        {
            if (e.Status == CONNECTED_STATUS)
                Debug.WriteLine(">>> READER STATUS: CONNECTED"); // 0 
            else
                Debug.WriteLine($">>> READER STATUS: FAILED ({e.Status})"); // value will be 2
        }
        private void SioBase_onReceived(object sender, ReceivedEventArgs e)
        {
            Debug.WriteLine("Response: " + BitConverter.ToString(e.Data));
            _rcp.ReciveBytePkt(e.Data);
        }
        // this is the method to check and validate the raw data from the reader
        private async void RcpBase_RxRspParsed(object sender, ProtocolEventArgs e)
        {
            var protocolPacket = e.Protocol;
            string hexResponse = BitConverter.ToString(protocolPacket.ToArray());


            switch (protocolPacket.Code)
            {
                case RcpBase.RCP_CMD_INFO:
                    Debug.WriteLine($"[RECV] Info Response: {hexResponse}");
                    break;
                case RcpBase.RCP_MM_GET_TEMPERATURE:
                    Debug.WriteLine($"[RECV] Temp Response: {hexResponse} ({(sbyte)protocolPacket.Payload[0]}°C)");
                    break;
                case RcpBase.RCP_MM_GET_TX_PWR:
                    Debug.WriteLine($"[RECV] Power Response: {hexResponse} ({protocolPacket.Payload[0]} dBm)");
                    break;
                case RcpBase.RCP_MM_GET_GPIO:
                    Debug.WriteLine($"[RECV] GPIO Response: {hexResponse}");
                    break;
                case RcpBase.RCP_MM_READ_C_UII:
                    
                    ProcessTagData(protocolPacket);
                    break;
            }
        }
        private async void ProcessTagData(ProtocolPacket protocolPacket)
        {
            // Type 2 (NOTI) or 5 (AUTO) indicates a successful tag read
            if (protocolPacket.Type == RcpBase.RCP_MSG_NOTI || protocolPacket.Type == RcpBase.RCP_MSG_AUTO)
            {
                // 1. Get length and Extract EPC
                int pcepclen = RcpBase.GetCodeLen(protocolPacket.Payload[1]);
                byte[] epcData = TagInfo.GetData(protocolPacket.Payload, 3, pcepclen - 2);
                string tagId = TagInfo.ByteArrayToHexString(epcData);

                LastTagRead = tagId;

                // 2. Validation Logic
                if (_registeredTags.Contains(tagId))
                {
                    _isProcessingTag = true;
                    Debug.WriteLine($"\n[MATCH] ********************************");
                    Debug.WriteLine($"[MATCH] ACCESS GRANTED: {tagId}");
                    Debug.WriteLine($"[MATCH] ********************************\n");

                    await TriggerBarrierAsync(); // relay logic

                    _isProcessingTag = false;
                }
                else
                {
                    Debug.WriteLine($"[DENIED] Tag {tagId} is not in the system.");
                }
            }
        }

        private async Task TriggerBarrierAsync()
        {
            try
            {
                // 1. Prepare the Open Command (Relay 1, State ON)
                byte[] openParam = new byte[] { GPIO, HIGH }; 
                //var openPacket = new ProtocolPacket(_rcp.Address, RcpBase.RCP_MM_SET_GPIO, RcpBase.RCP_MSG_CMD, openParam);
                var openPacket = new ProtocolPacket(_rcp.Address, RcpBase.RCP_MM_SET_GPIO, RcpBase.RCP_MSG_CMD, openParam);
                byte[] openPacketByte = openPacket.ToArray();
                Debug.WriteLine(">>> RELAY SIGNAL SENT: OPEN " + BitConverter.ToString(openPacketByte));
                _sio.Send(openPacket.ToArray());
                // 2. Keep the barrier open for 3 seconds
                await Task.Delay(3000);

                // 3. Prepare the Close Command (Relay 1, State OFF)
                byte[] closeParam = new byte[] { GPIO, LOW };
                var closePacket = new ProtocolPacket(_rcp.Address, RcpBase.RCP_MM_SET_GPIO, RcpBase.RCP_MSG_CMD, closeParam);
                byte[] closePacketByte = openPacket.ToArray();
                Debug.WriteLine(">>> RELAY SIGNAL SENT: CLOSE " + BitConverter.ToString(closePacketByte));
                _sio.Send(closePacket.ToArray());
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Barrier Trigger Error: " + ex.Message);
            }

        }
        public override void Dispose() // called the .net by self when shutdown the service
        {
            _sio.onStatus -= SioBase_onStatus;
            _sio.onReceived -= SioBase_onReceived;
            _rcp.RxRspParsed -= RcpBase_RxRspParsed;

            _sio.DisConnect();
            base.Dispose();
        }
        public async Task CheckReaderHealthAsync() // Changed to async Task
        {
            try
            {
                // 1. Info
                var pctInfo = new ProtocolPacket(_rcp.Address, RcpBase.RCP_CMD_INFO, RcpBase.RCP_MSG_CMD);
                Debug.WriteLine("\n[SENT] Requesting Reader Info: " + BitConverter.ToString(pctInfo.ToArray()));
                _sio.Send(pctInfo.ToArray());
                await Task.Delay(100); // Small gap to let response arrive

                // 2. Temp
                var pctTemp = new ProtocolPacket(_rcp.Address, RcpBase.RCP_MM_GET_TEMPERATURE, RcpBase.RCP_MSG_CMD);
                Debug.WriteLine("[SENT] Requesting Temperature: " + BitConverter.ToString(pctTemp.ToArray()));
                _sio.Send(pctTemp.ToArray());
                await Task.Delay(100);

                // 3. Power
                var pctPower = new ProtocolPacket(_rcp.Address, RcpBase.RCP_MM_GET_TX_PWR, RcpBase.RCP_MSG_CMD);
                Debug.WriteLine("[SENT] Requesting TX Power: " + BitConverter.ToString(pctPower.ToArray()));
                _sio.Send(pctPower.ToArray());
                await Task.Delay(100);

                // 4. GPIO
                var pctGPIO = new ProtocolPacket(_rcp.Address, RcpBase.RCP_MM_GET_GPIO, RcpBase.RCP_MSG_CMD);
                Debug.WriteLine("[SENT] Requesting GPIO Status: " + BitConverter.ToString(pctGPIO.ToArray()));
                _sio.Send(pctGPIO.ToArray());
                await Task.Delay(100);
            }
            catch (Exception ex) { Debug.WriteLine($"Health Check Error: {ex.Message}"); }
        }
    }
}