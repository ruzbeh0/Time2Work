#if RT_STALE_LEISURE_RECOVERY && RT_WORK_PROBES
using System.Globalization;
using System.Text;
using Game.Common;
using Game.Creatures;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;

namespace Time2Work.Systems
{
    public partial class StaleLeisureWorkRecoverySystem
    {
        // Nine optional read dependencies, acquired before the caller completes
        // producers. These snapshots neither retarget actors nor infer attendance
        // from ownership/attachment relationships.
        private DiagnosticReaders AcquireDiagnosticReaders() => new DiagnosticReaders {
            Owners = GetComponentLookup<Owner>(true),
            AttachedParents = GetComponentLookup<Attached>(true),
            Attachments = GetComponentLookup<Attachment>(true),
            Positions = GetComponentLookup<Transform>(true),
            PathInformation = GetComponentLookup<PathInformation>(true),
            PathElements = GetBufferLookup<PathElement>(true),
            Controllers = GetComponentLookup<Controller>(true),
            Prefabs = GetComponentLookup<PrefabRef>(true),
            Navigation = GetComponentLookup<HumanNavigation>(true)
        };

        private struct DiagnosticReaders
        {
            internal ComponentLookup<Owner> Owners;
            internal ComponentLookup<Attached> AttachedParents;
            internal ComponentLookup<Attachment> Attachments;
            internal ComponentLookup<Transform> Positions;
            internal ComponentLookup<PathInformation> PathInformation;
            internal BufferLookup<PathElement> PathElements;
            internal ComponentLookup<Controller> Controllers;
            internal ComponentLookup<PrefabRef> Prefabs;
            internal ComponentLookup<HumanNavigation> Navigation;
        }

        private string DescribeFollowup(Entity citizen, Entity employer, Entity workplace, Entity actor,
            Entity target, Entity building, ref Readers r, ref DiagnosticReaders d)
        {
            var text = new StringBuilder(2048);
            bool hasPurpose = r.Purposes.TryGetComponent(citizen, out var purpose);
            bool hasArrival = r.Arrivals.HasComponent(citizen);
            bool hasCitizenTarget = r.Targets.TryGetComponent(citizen, out var citizenTarget);
            text.Append("current-purpose=").Append(hasPurpose ? purpose.m_Purpose.ToString() : "absent")
                .Append(",citizen-valid=").Append(r.Valid(citizen))
                .Append(",citizen-exists=").Append(citizen != Entity.Null && r.Citizens.EntityExists(citizen))
                .Append(",worker-present=").Append(r.Workers.HasComponent(citizen))
                .Append(",deleted=").Append(r.Deleted.HasComponent(citizen))
                .Append(",temp=").Append(r.Temp.HasComponent(citizen))
                .Append(",destroyed=").Append(r.Destroyed.HasComponent(citizen))
                .Append(",arrived-present=").Append(hasArrival)
                .Append(",arrived-enabled=").Append(hasArrival && r.Arrivals.IsComponentEnabled(citizen))
                .Append(",citizen-target=").Append(hasCitizenTarget ? citizenTarget.m_Target : Entity.Null);

            text.Append("; queue=[");
            if (r.Trips.TryGetBuffer(citizen, out var trips))
            {
                text.Append("length=").Append(trips.Length);
                int shown = trips.Length < 4 ? trips.Length : 4;
                for (int i = 0; i < shown; i++)
                {
                    var trip = trips[i];
                    text.Append(",entry").Append(i).Append("={purpose=").Append(trip.m_Purpose)
                        .Append(",target=").Append(trip.m_TargetAgent).Append('}');
                }
                text.Append(",truncated=").Append(trips.Length > shown);
            }
            else text.Append("absent");
            text.Append(']');

            text.Append("; actor=[valid=").Append(r.Valid(actor));
            if (r.Residents.TryGetComponent(actor, out var resident))
                text.Append(",resident-citizen=").Append(resident.m_Citizen)
                    .Append(",resident-backlink=").Append(resident.m_Citizen == citizen)
                    .Append(",flags=").Append(resident.m_Flags).Append(",timer=").Append(resident.m_Timer);
            else text.Append(",resident=absent");
            if (r.Lanes.TryGetComponent(actor, out var lane))
                text.Append(",lane=").Append(lane.m_Lane).Append(",lane-flags=").Append(lane.m_Flags)
                    .Append(",queue-entity=").Append(lane.m_QueueEntity);
            else text.Append(",lane=absent");
            if (d.Navigation.TryGetComponent(actor, out var navigation))
                text.Append(",last-activity=").Append(navigation.m_LastActivity)
                    .Append(",target-activity=").Append(navigation.m_TargetActivity)
                    .Append(",transform-state=").Append(navigation.m_TransformState);
            else text.Append(",navigation=absent");
            if (r.Diverts.TryGetComponent(actor, out var divert))
                text.Append(",divert-purpose=").Append(divert.m_Purpose).Append(",divert-target=").Append(divert.m_Target)
                    .Append(",divert-data=").Append(divert.m_Data);
            else text.Append(",divert=absent");
            text.Append(",position="); AppendDiagnosticPosition(text, actor, ref d);
            text.Append(']');

            Entity vehicle = r.Vehicles.TryGetComponent(actor, out var currentVehicle) ? currentVehicle.m_Vehicle : Entity.Null;
            Entity controller = d.Controllers.TryGetComponent(vehicle, out var control) ? control.m_Controller : Entity.Null;
            text.Append("; vehicle=").Append(vehicle).Append(",vehicle-valid=").Append(r.Valid(vehicle))
                .Append(",controller=").Append(controller).Append(",controller-valid=").Append(r.Valid(controller));
            text.Append(",vehicle-position="); AppendDiagnosticPosition(text, vehicle, ref d);
            text.Append(",controller-position="); AppendDiagnosticPosition(text, controller, ref d);
            text.Append("; citizen-path=["); AppendDiagnosticPath(text, citizen, ref r, ref d); text.Append(']');
            text.Append("; actor-path=["); AppendDiagnosticPath(text, actor, ref r, ref d); text.Append(']');
            text.Append("; vehicle-path=["); AppendDiagnosticPath(text, vehicle, ref r, ref d); text.Append(']');
            text.Append("; controller-path=["); AppendDiagnosticPath(text, controller, ref r, ref d); text.Append(']');

            AppendDiagnosticHierarchy(text, "employer", employer, ref r, ref d);
            AppendDiagnosticHierarchy(text, "workplace", workplace, ref r, ref d);
            AppendDiagnosticHierarchy(text, "current-building", building, ref r, ref d);
            AppendDiagnosticHierarchy(text, "actor-target", target, ref r, ref d);
            return text.ToString();
        }

        private static void AppendDiagnosticPosition(StringBuilder text, Entity entity, ref DiagnosticReaders d)
        {
            if (!d.Positions.TryGetComponent(entity, out var transform)) { text.Append("unknown"); return; }
            text.Append(transform.m_Position.x.ToString("F1", CultureInfo.InvariantCulture)).Append('/')
                .Append(transform.m_Position.y.ToString("F1", CultureInfo.InvariantCulture)).Append('/')
                .Append(transform.m_Position.z.ToString("F1", CultureInfo.InvariantCulture));
        }

        private static void AppendDiagnosticPath(StringBuilder text, Entity entity, ref Readers r, ref DiagnosticReaders d)
        {
            text.Append("entity=").Append(entity).Append(",valid=").Append(r.Valid(entity));
            text.Append(",position="); AppendDiagnosticPosition(text, entity, ref d);
            if(r.Targets.TryGetComponent(entity,out var target))
                text.Append(",target=").Append(target.m_Target).Append(",target-property=")
                    .Append(r.Renters.TryGetComponent(target.m_Target,out var targetRenter)?targetRenter.m_Property:target.m_Target);
            else text.Append(",target=absent");
            bool hasOwner = r.Paths.TryGetComponent(entity, out var owner);
            if (hasOwner) text.Append(",flags=").Append(owner.m_State).Append(",index=").Append(owner.m_ElementIndex);
            else text.Append(",owner=absent");
            if (d.PathInformation.TryGetComponent(entity, out var info))
            {
                text.Append(",origin=").Append(info.m_Origin).Append(",destination=").Append(info.m_Destination)
                    .Append(",destination-property=").Append(r.Renters.TryGetComponent(info.m_Destination,out var destinationRenter)?destinationRenter.m_Property:info.m_Destination)
                    .Append(",methods=").Append(info.m_Methods).Append(",info-state=").Append(info.m_State)
                    .Append(",availability=").Append(info.m_TargetAvailability)
                    .Append(",duration-raw=").Append(info.m_Duration.ToString("R", CultureInfo.InvariantCulture))
                    .Append(",distance-raw=").Append(info.m_Distance.ToString("R", CultureInfo.InvariantCulture));
            }
            else text.Append(",info=absent");
            if (d.PathElements.TryGetBuffer(entity, out var elements))
            {
                text.Append(",elements=").Append(elements.Length);
                if (hasOwner && owner.m_ElementIndex >= 0 && owner.m_ElementIndex < elements.Length)
                    text.Append(",current-element-target=").Append(elements[owner.m_ElementIndex].m_Target);
                if (elements.Length > 0) text.Append(",last-element-target=").Append(elements[elements.Length - 1].m_Target);
            }
            else text.Append(",elements=absent");
        }

        private static void AppendDiagnosticHierarchy(StringBuilder text, string label, Entity entity,
            ref Readers r, ref DiagnosticReaders d)
        {
            text.Append("; ").Append(label).Append("=[");
            AppendDiagnosticNode(text, entity, ref r, ref d);
            text.Append(",owner-chain="); AppendDiagnosticChain(text, entity, false, ref r, ref d);
            text.Append(",attached-parent-chain="); AppendDiagnosticChain(text, entity, true, ref r, ref d);
            text.Append(']');
        }

        private static void AppendDiagnosticNode(StringBuilder text, Entity entity, ref Readers r, ref DiagnosticReaders d)
        {
            text.Append("{entity=").Append(entity).Append(",exists=")
                .Append(entity != Entity.Null && r.Citizens.EntityExists(entity)).Append(",valid=").Append(r.Valid(entity))
                .Append(",building=").Append(r.Buildings.HasComponent(entity)).Append(",work-provider=").Append(r.Providers.HasComponent(entity));
            if (r.Renters.TryGetComponent(entity, out var renter)) text.Append(",property=").Append(renter.m_Property);
            else text.Append(",property=absent");
            if (d.Prefabs.TryGetComponent(entity, out var prefab)) text.Append(",prefab=").Append(prefab.m_Prefab);
            else text.Append(",prefab=absent");
            if (d.Attachments.TryGetComponent(entity, out var attachment))
                text.Append(",attachment-child=").Append(attachment.m_Attached);
            if (d.AttachedParents.TryGetComponent(entity, out var attached))
                text.Append(",attached-parent=").Append(attached.m_Parent).Append(",old-attached-parent=").Append(attached.m_OldParent);
            text.Append(",position="); AppendDiagnosticPosition(text, entity, ref d); text.Append('}');
        }

        // Follow Owner or Attached.m_Parent upward, at most four edges each.
        // Attachment.m_Attached is a downward link and is logged, never mistaken
        // for an ancestor. A local value-type list detects cycles without a heap
        // allocation or recursive subtree/whole-city search.
        private static void AppendDiagnosticChain(StringBuilder text, Entity start, bool attachedParent,
            ref Readers r, ref DiagnosticReaders d)
        {
            text.Append('[');
            if (start == Entity.Null) { text.Append("stop=null]"); return; }
            FixedList128Bytes<Entity> visited = default;
            visited.Add(start);
            Entity current = start;
            for (int depth = 0; depth < 4; depth++)
            {
                if (!r.Citizens.EntityExists(current)) { text.Append("stop=missing]"); return; }
                Entity next;
                if (attachedParent)
                {
                    if (!d.AttachedParents.TryGetComponent(current, out var attached)) { text.Append("stop=no-parent]"); return; }
                    next = attached.m_Parent;
                }
                else
                {
                    if (!d.Owners.TryGetComponent(current, out var owner)) { text.Append("stop=no-owner]"); return; }
                    next = owner.m_Owner;
                }
                if (next == Entity.Null) { text.Append("stop=null]"); return; }
                for (int i = 0; i < visited.Length; i++)
                    if (visited[i] == next) { text.Append("stop=cycle,next=").Append(next).Append(']'); return; }
                visited.Add(next);
                AppendDiagnosticNode(text, next, ref r, ref d);
                text.Append(','); current = next;
            }
            text.Append("stop=depth-limit]");
        }
    }
}
#endif
