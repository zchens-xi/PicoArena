using NUnit.Framework;
using UnityEngine;
namespace PicoArena.Tests
{
    public class TouchCourtTests
    {
        [Test] public void SolveTipAndRejectSlipping()
        {
            var tip = new Vector3(.02f,-.08f,.06f);
            var point = new Vector3(-2,.1f,3);
            var poses = System.Array.ConvertAll(new[]{Quaternion.identity,Quaternion.Euler(0,0,40),
                Quaternion.Euler(0,0,-40),Quaternion.Euler(45,0,0)}, q=>new Pose(point-q*tip,q));
            Assert.IsTrue(TouchGeometry.Pivot(poses,out var found,out var origin));
            Assert.Less(Vector3.Distance(tip,found),.0001f);
            Assert.Less(Vector3.Distance(point,origin),.0001f);
            var good = poses[3];
            poses[3] = poses[0];
            Assert.IsFalse(TouchGeometry.Pivot(poses,out _,out _));
            poses[3] = new Pose(good.position+Vector3.forward*.15f,good.rotation);
            Assert.IsFalse(TouchGeometry.Pivot(poses,out _,out _));
        }
        [Test] public void GroundCornersMatchAndRejectWrongSide()
        {
            var size = new Vector2(3.099f,3.294f);
            for (int i=0;i<360;i+=13)
            {
                var pose = new Pose(new Vector3(5,.1f,-7),Quaternion.Euler(0,i,0));
                var p = new Vector3[4];
                ArenaSpace.FillCourtCorners(pose,size,p);
                Assert.IsTrue(TouchGeometry.Fit(p[0],p[1],p[2],size,out var fit,out _));
                Assert.Less(Vector3.Distance(pose.position,fit.position),.0001f);
                Assert.IsFalse(TouchGeometry.Fit(p[0],p[1],p[3],size,out _,out _));
                Assert.IsFalse(TouchGeometry.Fit(p[0],p[1],p[2]+Vector3.forward*.07f,size,out _,out _));
                Assert.IsFalse(TouchGeometry.Fit(p[1],p[0],p[2],size,out _,out _));
            }
        }
    }
}
