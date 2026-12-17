using NUnit.Framework;
using UnityEngine;

namespace PicoArena.Tests.EditMode
{
    public sealed class CourtRecoveryTests
    {
        [TestCase("A8110", "Phoenix", "PICO 4")]
        [TestCase("A8110", "PICO 4", "PICO 4")]
        [TestCase("other", "Phoenix", "Phoenix")]
        [TestCase("other", "PICO 4 Ultra", "PICO 4 Ultra")]
        public void SelectsNativeAnchorFamilyForKnownModelOnly(string model, string product, string expected)
        {
            Assert.AreEqual(expected, CourtRecovery.AnchorProduct(model, product));
        }

        private static Vector3[] Court() => new[]
        {
            new Vector3(-2, 0, -3), new Vector3(2, 0, -3),
            new Vector3(2, 0, 3), new Vector3(-2, 0, 3)
        };

        [Test]
        public void LegacyAnchorReprojectsSavedFloorAndHeadingAfterColdStart()
        {
            var old = new ManualRecord { uuid = System.Guid.NewGuid().ToString(),
                sample = System.Guid.NewGuid().ToString("N"), size = new Vector2(4, 6), corners = Court() };
            var record = JsonUtility.FromJson<ManualRecord>(JsonUtility.ToJson(old));
            Assert.IsTrue(record.Valid);
            var frame = new Pose(new Vector3(6, -.73f, 2), Quaternion.Euler(0, 125, 0));
            var points = new Vector3[4];
            Assert.IsTrue(record.TryProject(frame, false, points, out var fitted));
            Assert.That(fitted.position.y, Is.EqualTo(-.73f).Within(.001f));
            Assert.Less(Quaternion.Angle(fitted.rotation, frame.rotation), .05f);
            Assert.Less(Vector3.Distance(frame.position, fitted.position +
                fitted.rotation * Vector3.forward * ArenaSpace.CourtMidline), .001f);
            record.size = new Vector2(5, 6);
            Assert.IsFalse(record.TryProject(frame, false, points, out _));
            record.uuid = "";
            Assert.IsFalse(record.Valid);
        }

        [Test]
        public void CustomPerimeterRecoversAfterWakeWithNewOriginAndReorderedVertices()
        {
            var before = Court();
            before[2] += Vector3.right * .47f;
            var change = new Pose(new Vector3(3, .18f, -2), Quaternion.Euler(0, -87, 0));
            var after = new Vector3[4];
            for (int i = 0; i < 4; i++)
                after[(5 - i) % 4] = change.position + change.rotation * before[i];
            Assert.IsTrue(CourtRecovery.TryMatchBoundary(before, after, out Pose result));
            var record = new ManualRecord { sample = System.Guid.NewGuid().ToString("N"),
                size = new Vector2(4, 6), boundary = before, boundaryCorners = Court() };
            record = JsonUtility.FromJson<ManualRecord>(JsonUtility.ToJson(record));
            Assert.IsTrue(record.Valid);
            Assert.IsFalse(record.HasAnchor);
            var points = new Vector3[4];
            Assert.IsTrue(record.TryProject(result, true, points, out _));
            for (int i = 0; i < 4; i++)
                Assert.Less(Vector3.Distance(points[i], change.position + change.rotation * Court()[i]), .001f);
            after[0] += Vector3.left * .3f;
            Assert.IsFalse(CourtRecovery.TryMatchBoundary(before, after, out _));
            Assert.IsFalse(CourtRecovery.TryMatchBoundary(Court(), Court(), out _));
            Assert.IsFalse(CourtRecovery.TryMatchBoundary(before, null, out _));
        }

        [Test]
        public void StaleFirstPoseAndTrackingLossCannotInstantlySettle()
        {
            var filter = new CourtPoseStability();
            var final = new Pose(Vector3.right, Quaternion.Euler(0, 55, 0));
            Assert.IsFalse(filter.Accept(Pose.identity, 0));
            Assert.IsFalse(filter.Accept(final, 1));
            Assert.IsFalse(filter.Accept(final, 1.2f));
            Assert.IsFalse(filter.Accept(final, 1.4f));
            Assert.IsTrue(filter.Accept(final, 1.7f));
            filter.Reset();
            Assert.IsFalse(filter.Accept(final, 15));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        public void UnconfirmedSurveySurvivesRemovalAndRejoinAtEveryStep(int count)
        {
            var root = new GameObject("Draft recovery");
            try
            {
                var probe = root.AddComponent<ArenaProbe>();
                var serialized = new UnityEditor.SerializedObject(probe);
                serialized.FindProperty("arenaRoot").objectReferenceValue = root.transform;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                const string id = "manual:current";
                probe.SetRoomAnchor(id);
                const float height = .557f;
                probe.RecordManualFloor(height);
                var hits = Court();
                void Place(int index) => probe.PlaceManualCorner(new Ray(hits[index] + Vector3.up * 2f, Vector3.down));
                for (int i = 0; i < count; ++i) Place(i);

                for (int pass = 0; pass < 3; ++pass)
                {
                    probe.SuspendManualTracking();
                    if (pass == 1)
                    {
                        probe.ClearRoomAnchor();
                        probe.SuspendManualTracking();
                        probe.SetRoomAnchor(id);
                    }
                    Assert.AreEqual(count, probe.ManualCornerCount);
                    Assert.AreEqual(count == 4, probe.ManualAwaitingConfirmation);
                    Assert.IsFalse(probe.RoomAlignmentSettled);
                    Assert.IsEmpty(probe.ManualCourtSampleId);
                    StringAssert.Contains(count == 4 ? "A 确认" : $"{count + 1}/4", probe.SharedAnchorStatus);
                    for (int i = 0; i < count; ++i)
                        Assert.Less(Vector3.Distance(hits[i] + Vector3.up * height, probe.ManualCornerAt(i)), .001f);
                }

                for (int i = count; i < 4; ++i) Place(i);
                probe.ConfirmManualCourt();
                Assert.IsTrue(probe.HasSessionCourt);
                Assert.AreEqual(new Vector2(4, 6), probe.MeasuredCourtSize);
                Assert.AreEqual(height, root.transform.position.y, .001f);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void NewCourtOrDeliberateFloorUndoDiscardsDraft()
        {
            var root = new GameObject("Draft reset");
            try
            {
                var probe = root.AddComponent<ArenaProbe>();
                var ray = new Ray(Vector3.up, Vector3.down);
                probe.SetRoomAnchor("manual:first");
                probe.RecordManualFloor(.2f);
                Assert.IsTrue(probe.TryUndoManualCorner());
                probe.PlaceManualCorner(ray);
                Assert.AreEqual(0, probe.ManualCornerCount);
                probe.RecordManualFloor(.2f);
                probe.PlaceManualCorner(ray);
                Assert.AreEqual(1, probe.ManualCornerCount);
                probe.ClearRoomAnchor();
                probe.SetRoomAnchor("manual:new");
                probe.PlaceManualCorner(ray);
                Assert.AreEqual(0, probe.ManualCornerCount);
                Assert.IsFalse(probe.HasSessionCourt);
                StringAssert.Contains("记录地面高度", probe.SharedAnchorStatus);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RepeatedTrackingInterruptionsKeepConfirmedCourtOnlyForSameId(bool disconnect)
        {
            var root = new GameObject("Court recovery");
            try
            {
                var probe = root.AddComponent<ArenaProbe>();
                var serialized = new UnityEditor.SerializedObject(probe);
                serialized.FindProperty("arenaRoot").objectReferenceValue = root.transform;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                const string id = "manual:0f524426393843659ec7fb775ced7661";
                probe.SetRoomAnchor(id);
                var pose = new Pose(new Vector3(3, -.42f, 7), Quaternion.Euler(0, 71, 0));
                var size = new Vector2(4, 6);
                probe.SaveManualCourt(pose, size);
                var sample = probe.ManualCourtSampleId;
                probe.SetDirectorAdjustment(.12f, -.2f, 3f);
                var adjusted = root.transform.position;
                var heading = root.transform.rotation;

                for (int i = 0; i < 3; i++)
                {
                    probe.SuspendManualTracking();
                    if (disconnect)
                    {
                        probe.ClearRoomAnchor();
                        Assert.IsFalse(probe.HasSessionCourt);
                        root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    }
                    probe.SuspendManualTracking();
                    probe.SetRoomAnchor(id);
                    probe.SetDirectorAdjustment(.12f, -.2f, 3f);
                    Assert.IsTrue(probe.HasSessionCourt);
                    Assert.IsTrue(probe.RoomAlignmentSettled);
                    Assert.AreEqual(sample, probe.ManualCourtSampleId);
                    Assert.AreEqual(size, probe.MeasuredCourtSize);
                    Assert.AreEqual(adjusted, root.transform.position);
                    Assert.Less(Quaternion.Angle(heading, root.transform.rotation), .05f);
                }

                probe.SetRoomAnchor("manual:fd9609c02ddb465981dfea05ac38749d");
                Assert.IsFalse(probe.HasSessionCourt);
                Assert.IsFalse(probe.RoomAlignmentSettled);
                Assert.IsEmpty(probe.ManualCourtSampleId);
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
