namespace PlcCommunication.Core
{
    public class MqttBrokerConfig : ForwardServiceAuthConfig
    {
        public int Port { get; set; } = 1883;
    }
}
