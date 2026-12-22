using System;
using System.Collections.Generic;
using System.Text;

namespace CRM.Core.Enitites
{
    public class CntContact
    {
        public long Id { get; set; }
        public int TenantId { get; set; }
        public DateTime? LastActivityAt { get; set; }
    }
}
