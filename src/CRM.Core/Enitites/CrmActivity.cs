using System;
using System.Collections.Generic;
using System.Text;

namespace CRM.Core.Enitites
{
    public class CrmActivity
    {
        public long Id { get; set; }
        public int TenantId { get; set; }
        public long ContactId { get; set; }
        public string Title { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public bool WebhookSent { get; set; }
        public bool NotificationCreated { get; set; }
    }
}
