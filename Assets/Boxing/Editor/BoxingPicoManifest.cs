using System.IO;
using System.Xml;
using UnityEditor.Android;

namespace Hapbeat.Boxing.Editor
{
    // PICO OS reads these manifest entries; Quest ignores them, so one APK serves both headsets.
    // pvr.app.type=vr: launch as a VR app (PICO OpenXR Mobile SDK docs, chapter 4).
    // handtracking=1 with no "controller" entry + HAND_TRACKING permission: the app is hands only.
    // Same entries as PICO's Unity OpenXR SDK writes for "Hands Only" (Editor/PICOModifyAndroidManifest.cs).
    public sealed class BoxingPicoManifest : IPostGenerateGradleAndroidProject
    {
        public const string HandPermission="com.picovr.permission.HAND_TRACKING";
        public int callbackOrder=>100;
        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string manifest=Path.Combine(path,"src/main/AndroidManifest.xml");
            var xml=new XmlDocument(); xml.Load(manifest); AddManifestEntries(xml); xml.Save(manifest);
        }
        public static void AddManifestEntries(XmlDocument xml)
        {
            const string android="http://schemas.android.com/apk/res/android";
            XmlElement Find(XmlNode parent,string tag,string name)
            {
                foreach(XmlNode child in parent.ChildNodes)
                    if(child is XmlElement e && e.Name==tag && e.GetAttribute("name",android)==name) return e;
                return null;
            }
            XmlElement Ensure(XmlNode parent,string tag,string name)
            {
                var found=Find(parent,tag,name);
                if(found==null) {found=xml.CreateElement(tag); found.SetAttribute("name",android,name); parent.AppendChild(found);}
                return found;
            }
            var application=(XmlElement)xml.DocumentElement.SelectSingleNode("application");
            if(application==null) throw new UnityEditor.Build.BuildFailedException("AndroidManifest has no <application>.");
            Ensure(application,"meta-data","pvr.app.type").SetAttribute("value",android,"vr");
            Ensure(application,"meta-data","handtracking").SetAttribute("value",android,"1");
            var controller=Find(application,"meta-data","controller");
            if(controller!=null) application.RemoveChild(controller);
            Ensure(xml.DocumentElement,"uses-permission",HandPermission);
        }
    }
}
