using RestSharp;
using System;
using System.Threading.Tasks;

namespace MonitorAndStart.v3.Data
{
    public interface INotificationProvider
    {
        Task<bool> SendNotification(string engine, string apiChannel, string message);
    }

    public class NotificationProvider : INotificationProvider
    {
        public async Task<bool> SendNotification(string engine, string apiChannel, string message)
        {
            if (string.IsNullOrWhiteSpace(engine)) return false;

            var client = new RestClient();
            var request = new RestRequest();

            switch (engine)
            {
                case "Prowl":
                    client = new RestClient("https://api.prowlapp.com/publicapi/add");
                    request.AddQueryParameter("apikey", apiChannel);
                    request.AddQueryParameter("application", "Monitor and Start");
                    request.AddQueryParameter("description", $"[{Environment.MachineName}] {message}");
                    await client.PostAsync(request);
                    break;
                case "Ntfy":
                    client = new RestClient(apiChannel);
                    request.AddBody($"[{Environment.MachineName}] {message}");
                    request.AddHeader("X-Title", "Monitor and Start");
                    await client.PostAsync(request);
                    break;
                default:
                    return false;
            }

            return true;
        }
    }
}