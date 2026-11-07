using UnityEngine;
namespace RerunXR.Presentation {public sealed class OwnedUiMaterial:MonoBehaviour {public Material Value;void OnDestroy(){if(Value!=null)Destroy(Value);}}}