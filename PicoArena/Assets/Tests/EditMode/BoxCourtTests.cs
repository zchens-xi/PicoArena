using NUnit.Framework;
using UnityEngine;
namespace PicoArena.Tests
{
    public class BoxCourtTests
    {
        [TestCase(-1.52f,.11f)]
        [TestCase(.03f,.21f)]
        public void SurveySeparatesFloorFromGripHeights(float floorY,float elevation)
        {
            var floor=new BoxFloor();
            var pivot=new Vector3(-.3f,floorY,1.2f);
            var tip=new Vector3(.014f,-.095f,.025f);
            var q=new[]{Quaternion.identity,Quaternion.Euler(0,0,40),Quaternion.Euler(0,0,-40),Quaternion.Euler(40,0,0)};
            foreach(var rot in q)Assert.IsTrue(floor.Record(new Pose(pivot-rot*tip,rot)));
            Assert.IsTrue(floor.Ready);
            Assert.AreEqual(floorY,floor.Height,.0001f);
            var capture=new BoxCapture();
            Pose basis=default;
            var left=new Vector3(-.11f,floorY+elevation,1.4f);
            for(int i=0;i<60;i++)
                if(capture.Sample(left,left+Vector3.right*.22f,i*.02f,floor.Height,out basis,out _))break;
            Assert.AreEqual(floorY,basis.position.y,.0001f);
            floor.Undo();Assert.IsFalse(floor.Ready);
            Assert.IsFalse(floor.Record(new Pose(pivot-Vector3.forward*.1f,q[3])));
            Assert.AreEqual(0,floor.Count);
        }
        [Test] public void LayoutPreservesGripOriginAndHeading()
        {
            for(int i=0;i<360;i+=10)
            {
                var capture=new BoxCapture();var q=Quaternion.Euler(0,i,0);
                var mid=new Vector3(3,.1f,-2);
                var delta=q*Vector3.right*.12f;
                Pose basis=default;
                for(int j=0;j<=60;j++)
                    if(capture.Sample(mid-delta,mid+delta,j/60f,0,out basis,out _))break;
                Assert.Less(Vector3.Distance(basis.position,new Vector3(3,0,-2)),.001f);
                var layout=new BoxLayout{rev=1,x=.25f,z=-.4f};
                var pose=BoxCapture.Court(basis,layout);
                Assert.Less(Vector3.Distance(pose.position+pose.forward*ArenaSpace.CourtMidline,
                    basis.position+q*new Vector3(.25f,0,-.4f)),.001f);
                Assert.Less(Vector3.Distance(q*Vector3.forward,pose.forward),.001f);
            }
        }
        [Test] public void BadAndMovingSamplesDoNotLock()
        {
            var c=new BoxCapture();
            for(int i=0;i<90;i++){
                var pos=Vector3.forward*(i*.012f);
                Assert.IsFalse(c.Sample(pos,pos+Vector3.right*.23f,i*.02f,0,out _,out _));
            }
            Assert.IsFalse(c.Sample(default,default,2,0,out _,out _));
            Assert.IsFalse(c.Sample(default,new Vector3(.2f,.2f,0),2,0,out _,out _));
        }
        [Test] public void MovingVirtualCourtNeverMovesPhysicalBasis()
        {
            var root=new GameObject("Box test");
            try
            {
                var probe=root.AddComponent<ArenaProbe>();
                var serialized=new UnityEditor.SerializedObject(probe);
                serialized.FindProperty("arenaRoot").objectReferenceValue=root.transform;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                probe.TouchSize=new Vector2(3,4);
                probe.SetRoomAnchor("manual:box-test");
                probe.SyncBox(new BoxLayout{rev=1});
                var q=Quaternion.Euler(0,35,0);
                var origin=new Vector3(2,0,1);
                probe.LockBoxOrigin(new Pose(origin,q));
                string sample=probe.ManualCourtSampleId;
                Assert.AreEqual(32,sample.Length);
                probe.SuspendManualTracking();
                probe.TouchSize=new Vector2(4,6);
                probe.SyncBox(new BoxLayout{rev=2,x=.12f,z=-.5f});
                probe.LockBoxOrigin(new Pose(new Vector3(3,2,5),Quaternion.identity));
                Assert.AreEqual(sample,probe.ManualCourtSampleId);
                Assert.AreEqual(new Vector2(4,6),probe.MeasuredCourtSize);
                Assert.Less(Vector3.Distance(root.transform.TransformPoint(Vector3.forward*1.55f),origin+q*new Vector3(.12f,0,-.5f)),.001f);
                probe.SyncBox(new BoxLayout{rev=3});
                Assert.Less(Vector3.Distance(root.transform.TransformPoint(Vector3.forward*1.55f),origin),.001f);
                probe.SetRoomAnchor("manual:replacement");
                probe.SyncBox(new BoxLayout{rev=1});
                Assert.IsFalse(probe.SharedAnchorLocated);
                Assert.IsEmpty(probe.ManualCourtSampleId);
            }
            finally{Object.DestroyImmediate(root);}
        }

        [Test] public void LayoutRevisionIsOnTheWire()
        {
            var room=JsonUtility.FromJson<RoomStateDto>("{\"box\":{\"rev\":9,\"x\":-1.2,\"z\":3}}");
            Assert.AreEqual(-1.2f,room.box.x);
            StringAssert.Contains("\"boxRev\":9",ArenaLanSync.BuildTrackingJson("user",true,"manual:x",false,boxRev:room.box.rev));
        }
    }
}
