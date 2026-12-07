#if RT_WORK_PROBES
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Game.Buildings;
using Game.Common;
using Game.Companies;
using Game.Objects;
using Game.Prefabs;
using Time2Work.Utils;
using Unity.Collections;
using Unity.Entities;

namespace Time2Work.Systems
{
    public partial class WorkJourneyProbeSystem
    {
        private readonly HashSet<long> m_WorkplaceEvidence = new HashSet<long>();
        private long m_WorkplaceEvidenceDay;
        private void ResetWorkplaceEvidence() { m_WorkplaceEvidence.Clear(); m_WorkplaceEvidenceDay=0; }
        // Only acquired on the existing five-minute progress pass, before the
        // caller completes dependencies. No additional scan or Burst job.
        private WorkplaceReaders AcquireWorkplaceReaders() => new WorkplaceReaders {
            Owners=GetComponentLookup<Owner>(true), Parents=GetComponentLookup<Attached>(true), Attachments=GetComponentLookup<Attachment>(true),
            Prefabs=GetComponentLookup<PrefabRef>(true), Positions=GetComponentLookup<Transform>(true),
            Buildings=GetComponentLookup<Building>(true), Providers=GetComponentLookup<WorkProvider>(true)
        };
        private struct WorkplaceReaders
        {
            internal ComponentLookup<Owner> Owners;
            internal ComponentLookup<Attached> Parents;
            internal ComponentLookup<Attachment> Attachments;
            internal ComponentLookup<PrefabRef> Prefabs;
            internal ComponentLookup<Transform> Positions;
            internal ComponentLookup<Building> Buildings;
            internal ComponentLookup<WorkProvider> Providers;
        }
        private void LogWorkplaceEvidence(WorkJourneyProbeLedger.Entry entry,Entity citizen,Entity employer,Entity workplace,
            Entity building,DateTime now,ref Readers r,ref WorkplaceReaders d)
        {
            long day=now.AddHours(-3).Date.Ticks;
            if(day!=m_WorkplaceEvidenceDay){m_WorkplaceEvidence.Clear();m_WorkplaceEvidenceDay=day;}
            // One snapshot per watched citizen/day, at most32in a workday.
            // Relationships are evidence only and never authorize attendance.
            if(m_WorkplaceEvidence.Count>=32||!m_WorkplaceEvidence.Add(entry.Citizen))return;
            var text=new StringBuilder(2048);
            text.Append("Workplace relationship evidence ").Append(now.ToString("yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture))
                .Append(": citizen=").Append(citizen).Append(", employer=").Append(employer).Append(", scheduled-site=").Append(workplace)
                .Append(", current-building=").Append(building).Append(", record-day=").Append(entry.Day)
                .Append(", purpose=Working, strict-working=False, diagnostic-only=True");
            AppendWorkplaceHierarchy(text,"employer",employer,ref r,ref d);
            AppendWorkplaceHierarchy(text,"scheduled-site",workplace,ref r,ref d);
            AppendWorkplaceHierarchy(text,"current-building",building,ref r,ref d);
            Log.Info(text.Append(". Shared ownership/attachment or proximity is not proof of employment attendance; strict counts and uncertainty protection are unchanged.").ToString());
        }
        private static void AppendWorkplaceHierarchy(StringBuilder text,string label,Entity entity,ref Readers r,ref WorkplaceReaders d)
        {
            text.Append("; ").Append(label).Append("=[");AppendWorkplaceNode(text,entity,ref r,ref d);
            text.Append(",owner-chain=");AppendWorkplaceChain(text,entity,false,ref r,ref d);
            text.Append(",attached-parent-chain=");AppendWorkplaceChain(text,entity,true,ref r,ref d);text.Append(']');
        }
        private static void AppendWorkplaceNode(StringBuilder text,Entity entity,ref Readers r,ref WorkplaceReaders d)
        {
            bool exists=entity!=Entity.Null&&r.Citizens.EntityExists(entity);
            text.Append("{entity=").Append(entity).Append(",exists=").Append(exists);
            if(!exists){text.Append('}');return;}
            text.Append(",deleted=").Append(r.Deleted.HasComponent(entity)).Append(",temp=").Append(r.Temp.HasComponent(entity))
                .Append(",building=").Append(d.Buildings.HasComponent(entity)).Append(",work-provider=").Append(d.Providers.HasComponent(entity));
            if(r.Renters.TryGetComponent(entity,out var renter))text.Append(",property=").Append(renter.m_Property);
            if(d.Prefabs.TryGetComponent(entity,out var prefab))text.Append(",prefab=").Append(prefab.m_Prefab);
            if(d.Attachments.TryGetComponent(entity,out var attachment))text.Append(",attachment-child=").Append(attachment.m_Attached);
            if(d.Parents.TryGetComponent(entity,out var parent))text.Append(",attached-parent=").Append(parent.m_Parent).Append(",old-parent=").Append(parent.m_OldParent);
            if(d.Positions.TryGetComponent(entity,out var transform))text.AppendFormat(CultureInfo.InvariantCulture,",position={0:F1}/{1:F1}/{2:F1}",transform.m_Position.x,transform.m_Position.y,transform.m_Position.z);
            text.Append('}');
        }
        private static void AppendWorkplaceChain(StringBuilder text,Entity start,bool attached,ref Readers r,ref WorkplaceReaders d)
        {
            text.Append('[');FixedList128Bytes<Entity> visited=default;Entity current=start;
            for(int depth=0;depth<4;depth++)
            {
                if(current==Entity.Null||!r.Citizens.EntityExists(current)){text.Append("stop=missing]");return;}
                visited.Add(current);Entity next;
                if(attached){if(!d.Parents.TryGetComponent(current,out var parent)){text.Append("stop=no-parent]");return;}next=parent.m_Parent;}
                else{if(!d.Owners.TryGetComponent(current,out var owner)){text.Append("stop=no-owner]");return;}next=owner.m_Owner;}
                if(next==Entity.Null){text.Append("stop=null]");return;}
                for(int i=0;i<visited.Length;i++)if(visited[i]==next){text.Append("stop=cycle,next=").Append(next).Append(']');return;}
                AppendWorkplaceNode(text,next,ref r,ref d);text.Append(',');current=next;
            }
            text.Append("stop=depth-limit]");
        }
    }
}
#endif
