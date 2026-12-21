#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mandrill.Model;

namespace Mandrill
{
    internal partial class MandrillMessagesApi : IMandrillMessagesApi
    {
        private const string SendAtDateFormat = "yyyy-MM-dd HH:mm:ss";

        internal MandrillMessagesApi(MandrillApi mandrillApi)
        {
            MandrillApi = mandrillApi;
        }

        public MandrillApi MandrillApi { get; private set; }

        public Task<IList<MandrillSendMessageResponse>> SendAsync(MandrillMessage message, bool async = false,
            string? ipPool = null, DateTime? sendAtUtc = null, CancellationToken cancellationToken = default)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));

            if (sendAtUtc != null && sendAtUtc.Value.Kind != DateTimeKind.Utc)
            {
                throw new ArgumentException("date must be in utc", nameof(sendAtUtc));
            }

            return
                MandrillApi.PostAsync<MandrillSendMessageRequest, IList<MandrillSendMessageResponse>>(
                    "messages/send", new MandrillSendMessageRequest
                    {
                        Message = message,
                        Async = async,
                        IpPool = ipPool,
                        SendAt = sendAtUtc?.ToString(SendAtDateFormat, CultureInfo.InvariantCulture)
                    }, cancellationToken);
        }

        public Task<IList<MandrillSendMessageResponse>> SendTemplateAsync(MandrillMessage message, string templateName,
            IList<MandrillTemplateContent>? templateContent = null, bool async = false,
            string? ipPool = null, DateTime? sendAtUtc = null, CancellationToken cancellationToken = default)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            if (templateName == null) throw new ArgumentNullException(nameof(templateName));

            if (sendAtUtc != null && sendAtUtc.Value.Kind != DateTimeKind.Utc)
            {
                throw new ArgumentException("date must be in utc", nameof(sendAtUtc));
            }

            return
                MandrillApi.PostAsync<MandrillSendMessageRequest, IList<MandrillSendMessageResponse>>(
                    "messages/send-template",
                    new MandrillSendTemplateRequest
                    {
                        Message = message,
                        TemplateName = templateName,
                        TemplateContent = templateContent?.ToList(),
                        Async = async,
                        IpPool = ipPool,
                        SendAt = sendAtUtc?.ToString(SendAtDateFormat, CultureInfo.InvariantCulture)
                    }, cancellationToken);
        }

        public Task<IList<MandrillSendMessageResponse>> SendRawAsync(string rawMessage, string? fromEmail = null,
            string? fromName = null, IList<string>? to = null, bool? async = null,
            string? ipPool = null, DateTime? sendAtUtc = null, string? returnPathDomain = null, CancellationToken cancellationToken = default)
        {
            if (rawMessage == null) throw new ArgumentNullException(nameof(rawMessage));

            if (sendAtUtc != null && sendAtUtc.Value.Kind != DateTimeKind.Utc)
            {
                throw new ArgumentException("date must be in utc", nameof(sendAtUtc));
            }

            return
                MandrillApi.PostAsync<MandrillSendRawMessageRequest, IList<MandrillSendMessageResponse>>(
                    "messages/send-raw",
                    new MandrillSendRawMessageRequest
                    {
                        RawMessage = rawMessage,
                        FromEmail = fromEmail,
                        FromName = fromName,
                        To = to?.ToList(),
                        Async = async,
                        IpPool = ipPool,
                        SendAt = sendAtUtc?.ToString(SendAtDateFormat, CultureInfo.InvariantCulture),
                        ReturnPathDomain = returnPathDomain
                    }, cancellationToken);
        }

        public Task<IList<MandrillMessageInfo>> SearchAsync(string query, DateOnly? dateFrom = null,
            DateOnly? dateTo = null, IList<string>? tags = null, IList<string>? senders = null,
            IList<string>? apiKeys = null, int? limit = null, CancellationToken cancellationToken = default)
        {
            return
                MandrillApi.PostAsync<MandrillMessageSearchRequest, IList<MandrillMessageInfo>>("messages/search",
                    new MandrillMessageSearchRequest
                    {
                        DateFrom = dateFrom,
                        DateTo = dateTo,
                        Query = query,
                        Tags = tags?.ToList(),
                        Senders = senders?.ToList(),
                        ApiKeys = apiKeys?.ToList(),
                        Limit = limit
                    }, cancellationToken);
        }

        public Task<IList<MandrillMessageTimeSeries>> SearchTimeSeriesAsync(string query, DateOnly? dateFrom = null,
            DateOnly? dateTo = null, IList<string>? tags = null,
            IList<string>? senders = null, CancellationToken cancellationToken = default)
        {
            return
                MandrillApi.PostAsync<MandrillMessageSearchRequest, IList<MandrillMessageTimeSeries>>(
                    "messages/search-time-series",
                    new MandrillMessageSearchRequest
                    {
                        DateFrom = dateFrom,
                        DateTo = dateTo,
                        Query = query,
                        Tags = tags?.ToList(),
                        Senders = senders?.ToList()
                    }, cancellationToken);
        }

        public Task<MandrillMessageInfo> InfoAsync(string id, CancellationToken cancellationToken = default)
        {
            return MandrillApi.PostAsync<MandrillMessageInfoRequest, MandrillMessageInfo>("messages/info",
                new MandrillMessageInfoRequest
                {
                    Id = id
                }, cancellationToken);
        }

        public Task<MandrillMessageContent> ContentAsync(string id, CancellationToken cancellationToken = default)
        {
            return MandrillApi.PostAsync<MandrillMessageInfoRequest, MandrillMessageContent>("messages/content",
                new MandrillMessageInfoRequest
                {
                    Id = id
                }, cancellationToken);
        }

        public Task<MandrillParsedMessage> ParseAsync(string rawMessage, CancellationToken cancellationToken = default)
        {
            if (rawMessage == null) throw new ArgumentNullException(nameof(rawMessage));

            return MandrillApi.PostAsync<MandrillSendRawMessageRequest, MandrillParsedMessage>("messages/parse",
                new MandrillSendRawMessageRequest
                {
                    RawMessage = rawMessage
                }, cancellationToken);
        }

        public Task<IList<MandrillMessageScheduleInfo>> ListScheduledAsync(string? to = null, CancellationToken cancellationToken = default)
        {
            return
                MandrillApi.PostAsync<MandrillScheduleRequest, IList<MandrillMessageScheduleInfo>>(
                    "messages/list-scheduled",
                    new MandrillScheduleRequest
                    {
                        To = to
                    }, cancellationToken);
        }

        public Task<MandrillMessageScheduleInfo> RescheduleAsync(string id, DateTime sendAtUtc, CancellationToken cancellationToken = default)
        {
            if (id == null) throw new ArgumentNullException(nameof(id));
            if (sendAtUtc.Kind != DateTimeKind.Utc)
                throw new ArgumentException("date must be in utc", nameof(sendAtUtc));

            return
                MandrillApi.PostAsync<MandrillScheduleRequest, MandrillMessageScheduleInfo>("messages/reschedule",
                    new MandrillScheduleRequest
                    {
                        Id = id,
                        SendAt = sendAtUtc.ToString(SendAtDateFormat, CultureInfo.InvariantCulture)
                    }, cancellationToken);
        }

        public Task<MandrillMessageScheduleInfo> CancelScheduledAsync(string id, CancellationToken cancellationToken = default)
        {
            if (id == null) throw new ArgumentNullException(nameof(id));

            return
                MandrillApi.PostAsync<MandrillScheduleRequest, MandrillMessageScheduleInfo>(
                    "messages/cancel-scheduled",
                    new MandrillScheduleRequest
                    {
                        Id = id,
                    }, cancellationToken);
        }

        public Task<IList<MandrillSmsMessage>> SendSmsAsync(MandrillSmsDetails sms,
            IList<MandrillRcptMergeVar>? mergeVars = null,
            IList<MandrillMergeVar>? globalMergeVars = null,
            bool? async = null, CancellationToken cancellationToken = default)
        {
            if (sms == null) throw new ArgumentNullException(nameof(sms));

            return MandrillApi.PostAsync<MandrillSendSmsRequest, IList<MandrillSmsMessage>>(
                "messages/send-sms",
                new MandrillSendSmsRequest
                {
                    Message = new MandrillSmsMessageObject
                    {
                        Sms = sms,
                        GlobalMergeVars = globalMergeVars?.ToList(),
                        MergeVars = mergeVars?.ToList()
                    },
                    Async = async
                }, cancellationToken);
        }

        public Task<IList<MandrillSendMessageResponse>> SendMcTemplateAsync(MandrillMessage message,
            int mcTemplateId,
            MandrillMcTemplateVersion? mcTemplateVersion = null,
            bool async = false,
            string? ipPool = null,
            DateTime? sendAtUtc = null, CancellationToken cancellationToken = default)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));

            if (sendAtUtc != null && sendAtUtc.Value.Kind != DateTimeKind.Utc)
                throw new ArgumentException("date must be in utc", nameof(sendAtUtc));

            return MandrillApi.PostAsync<MandrillSendMcTemplateRequest, IList<MandrillSendMessageResponse>>(
                "messages/send-mc-template",
                new MandrillSendMcTemplateRequest
                {
                    McTemplateId = mcTemplateId,
                    McTemplateVersion = mcTemplateVersion,
                    Message = message,
                    Async = async,
                    IpPool = ipPool,
                    SendAt = sendAtUtc?.ToString(SendAtDateFormat, CultureInfo.InvariantCulture)
                }, cancellationToken);
        }
    }
}
