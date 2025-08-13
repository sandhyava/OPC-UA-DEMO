// See https://aka.ms/new-console-template for more information
using System;
using System.Collections.Generic;
using System.Threading;
using System.Xml;
using Opc.Ua;
using Opc.Ua.Server;

namespace XmlOpcUaServer
{
    class Program
    {
        static void Main(string[] args)
        {
            try
            {
                Console.WriteLine("Starting OPC UA Server with XML data source...");
                
                // Create and configure server
                var server = new XmlDataServer();
                var config = CreateApplicationConfiguration();
                
                // Start server
                server.Start(config);
                
                Console.WriteLine($"Server started at opc.tcp://localhost:48010");
                Console.WriteLine("Press Ctrl+C to exit...");
                
                // Keep server running
                while (true)
                {
                    Thread.Sleep(1000);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Server error: {ex.Message}");
            }
        }

        private static ApplicationConfiguration CreateApplicationConfiguration()
        {
            return new ApplicationConfiguration()
            {
                ApplicationName = "XmlOpcUaServer",
                ApplicationUri = $"urn:{System.Net.Dns.GetHostName()}:XmlOpcUaServer",
                ApplicationType = ApplicationType.Server,
                SecurityConfiguration = new SecurityConfiguration
                {
                    ApplicationCertificate = new CertificateIdentifier
                    {
                        StoreType = "Directory",
                        StorePath = @"%CommonApplicationData%\OPC Foundation\CertificateStores\MachineDefault",
                        SubjectName = "CN=XmlOpcUaServer, O=MyOrganization"
                    },
                    AutoAcceptUntrustedCertificates = true // For testing only
                },
                ServerConfiguration = new ServerConfiguration
                {
                    BaseAddresses = { "opc.tcp://localhost:48010" },
                    SecurityPolicies = new ServerSecurityPolicyCollection
                    {
                        new ServerSecurityPolicy
                        {
                            SecurityMode = MessageSecurityMode.None,
                            SecurityPolicyUri = SecurityPolicies.None
                        }
                    },
                    UserTokenPolicies = new UserTokenPolicyCollection
                    {
                        new UserTokenPolicy(UserTokenType.Anonymous)
                    }
                },
                TransportQuotas = new TransportQuotas { OperationTimeout = 15000 }
            };
        }
    }
 public class XmlDataServer : StandardServer
    {
        private XmlDataNodeManager _nodeManager;
        private Timer _refreshTimer;
        private const string XmlFilePath = "config.xml";

        protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration)
        {
            // Create our custom node manager
            _nodeManager = new XmlDataNodeManager(server, configuration, XmlFilePath);
            
            // Return master node manager with our custom node manager
            return new MasterNodeManager(server, configuration, null, new INodeManager[] { _nodeManager });
        }

        protected override void OnServerStarted(IServerInternal server)
        {
            base.OnServerStarted(server);
            
            // Setup timer to refresh values from XML periodically (every 5 seconds)
            _refreshTimer = new Timer(RefreshValues, null, 5000, 5000);
        }

        private void RefreshValues(object state)
        {
            try
            {
                _nodeManager?.UpdateValuesFromXml();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error refreshing values: {ex.Message}");
            }
        }

        protected override void Dispose(bool disposing)
        {
            _refreshTimer?.Dispose();
            base.Dispose(disposing);
        }
    }

    public class XmlDataNodeManager : CustomNodeManager2
    {
        private readonly string _xmlFilePath;
        private readonly Dictionary<string, BaseDataVariableState> _variables = new Dictionary<string, BaseDataVariableState>();
        private ushort _namespaceIndex;

        public XmlDataNodeManager(IServerInternal server, ApplicationConfiguration configuration, string xmlFilePath) 
            : base(server, configuration)
        {
            _xmlFilePath = xmlFilePath;
            
            // Define our custom namespace
            string[] namespaceUrls = { "http://myorganization.com/XmlOpcUaServer/" };
            SetNamespaces(namespaceUrls);
        }

        public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
        {
            lock (Lock)
            {
                _namespaceIndex = Server.NamespaceUris.GetIndexOrAppend("http://myorganization.com/XmlOpcUaServer/");
                
                // Create a folder to contain our variables
                var folder = new FolderState(null)
                {
                    NodeId = new NodeId("XmlData", _namespaceIndex),
                    BrowseName = new QualifiedName("XmlData", _namespaceIndex),
                    DisplayName = new LocalizedText("XmlData"),
                    WriteMask = AttributeWriteMask.None,
                    UserWriteMask = AttributeWriteMask.None,
                    EventNotifier = EventNotifiers.None
                };
                
                AddRootNode(folder);

                // Create variables from XML
                CreateVariablesFromXml(folder);
            }
        }

        private void CreateVariablesFromXml(FolderState parentFolder)
        {
            try
            {
                var doc = new XmlDocument();
                doc.Load(_xmlFilePath);

                var valueNodes = doc.SelectNodes("/OpcUaValues/Value");
                if (valueNodes == null || valueNodes.Count == 0)
                {
                    Console.WriteLine("No values found in XML file");
                    return;
                }

                foreach (XmlNode node in valueNodes)
                {
                    string id = node.Attributes?["id"]?.Value ?? $"Variable{_variables.Count + 1}";
                    string valueText = node.InnerText;

                    if (double.TryParse(valueText, out double value))
                    {
                        var variable = new BaseDataVariableState(parentFolder)
                        {
                            NodeId = new NodeId(id, _namespaceIndex),
                            BrowseName = new QualifiedName(id, _namespaceIndex),
                            DisplayName = new LocalizedText(id),
                            DataType = DataTypeIds.Double,
                            ValueRank = ValueRanks.Scalar,
                            AccessLevel = AccessLevels.CurrentRead,
                            UserAccessLevel = AccessLevels.CurrentRead,
                            Historizing = false,
                            Value = value,
                            StatusCode = StatusCodes.Good,
                            Timestamp = DateTime.UtcNow
                        };

                        parentFolder.AddChild(variable);
                        _variables[id] = variable;
                        
                        Console.WriteLine($"Created variable: {id} = {value}");
                    }
                    else
                    {
                        Console.WriteLine($"Invalid number format for {id}: {valueText}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error reading XML file: {ex.Message}");
            }
        }

        public void UpdateValuesFromXml()
        {
            try
            {
                var doc = new XmlDocument();
                doc.Load(_xmlFilePath);

                var valueNodes = doc.SelectNodes("/OpcUaValues/Value");
                if (valueNodes == null) return;

                foreach (XmlNode node in valueNodes)
                {
                    string id = node.Attributes?["id"]?.Value;
                    if (string.IsNullOrEmpty(id) || !_variables.TryGetValue(id, out var variable)) 
                        continue;

                    if (double.TryParse(node.InnerText, out double newValue))
                    {
                        lock (Lock)
                        {
                            variable.Value = newValue;
                            variable.Timestamp = DateTime.UtcNow;
                            variable.StatusCode = StatusCodes.Good;
                            
                            // Notify subscribers of the change
                            variable.ClearChangeMasks(Server.SystemContext, false);
                        }
                        
                        Console.WriteLine($"Updated {id} to {newValue}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error updating values from XML: {ex.Message}");
            }
        }
    }
}