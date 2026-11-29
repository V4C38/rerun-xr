using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Pinned Rerun colors, typography and room-scale presentation tokens.</summary>
    [CreateAssetMenu(menuName = "Rerun XR/Theme")]
    public sealed class RerunTheme : ScriptableObject
    {
        public const int DefaultBodyTextSize=20,DefaultHeadingTextSize=22,DefaultMetadataTextSize=15;
        public const float DefaultTitleBarHeight=48,DefaultViewPadding=12;
        public const float PanelRevealSeconds=.7f;
        public float gazeSpotRadius=.012f,gazeSpotBrightness=.02f,panelFollowResponse=1.2f,panelFollowSpeed=.8f;
        public float controlStrokeWidth=.00702f,controlDistanceMaximum=1.5f,modelGatePreviewRatio=.0625f;
        public float hoverIn=.1f,hoverOut=.075f,tutorialOutlineSeconds=.5f,tutorialTransition=.4f;
        public Color controlHover = new Color32(140,140,140,255),controlSelected = new Color32(235,235,235,255);
        public float tutorialStrokeDegrees=.24f,tutorialLeaderDegrees=.12f;
        public Color tutorialAccent = new Color32(198,164,255,255);
        public Color backgroundBottom = new Color32(0,0,0,255), backgroundTop = new Color32(34,34,34,255);
        public Color panel = new Color32(13,13,13,255), title = new Color32(23,23,23,255);
        public Color stroke = new Color32(39,38,38,255), hover = new Color32(55,78,104,255), dataWell = Color.black;
        public Color text = new Color32(204,204,204,255), textStrong = Color.white, textSubdued = new Color32(85,85,85,255);
        public Color selection = new Color32(24,106,221,255), focus = new Color32(0,75,194,255);
        public Color success = new Color32(0,218,126,255), warning = new Color32(255,122,12,255), error = new Color32(171,1,22,255);
        public Color graphRange = new Color32(212,219,255,255), graphOutside = new Color32(191,191,191,255), cursor = Color.white;
        public float bodySize=12.5f, smallSize=10.5f, h3Size=16, h4Size=13, eyebrowSize=11;
        public float minimumControlSize=60, controlGap=8, panelFacingSettle=1f;
        public float titleBarHeight=DefaultTitleBarHeight, listItemHeight=24, viewPadding=DefaultViewPadding, panelMargin=16;
        public float radiusPanel=10, radiusWell=6, radiusChip=4, hairline=1, selectionWorldWidth=.001f;
        public float settle=.45f, exit=.30f, xrScale=1.6f;
        public float baseOpacity=.85f, baseRadius=.3f, baseThickness=.002f, baseGridSpacing=.05f;
        public float baseEdgeWidth=.001f, baseGridWidth=.0005f, baseHoverTint=.15f, baseGrabTint=.2f;
        public float loadingEdgeAmplitude=.15f, loadingEdgeSpeed=.6f;
        public float motionManipulate=.06f, motionReduced=.2f, motionPanelStagger=.03f, motionTimelineDelay=.06f, motionMapExitDelay=.06f;
        public float motionAppearY=.03f, motionAppearScale=.97f, motionExitDistance=.02f, motionExitScale=.98f;
        public float motionPanelDistance=.04f, motionPanelScale=.96f;
        public float panelArcRadius=1.1f,mapDistance=1.2f,timelineBelowBase=.15f;
        public float handFilterMinCutoff=1.2f,handFilterBeta=8f,handFilterDerivativeCutoff=1f;
        public float grabMinScale=.2f,grabMaxScale=1000f,grabResistance=.15f,grabNearMargin=.025f,grabRayDistance=5f;
        public float wristDiameter=.026f,wristOpenDelay=.28f,wristCloseDelay=.08f,wristHoverDistance=.015f;
        public float wristMenuOffset=.06f;
        public float wristContactDistance=.004f,wristPressDepth=.001f,wristFacingThreshold=.1f;
        Font bodyFont,monoFont;
        public Font EnglishBodyFont => bodyFont!=null?bodyFont:(bodyFont=Resources.Load<Font>("RerunXR/Fonts/Inter-Medium"));
        public Font BodyFont => UiLocalization.FontFor(EnglishBodyFont,null);
        public Font MonoFont => monoFont!=null?monoFont:(monoFont=Resources.Load<Font>("RerunXR/Fonts/JetBrainsMono-Regular"));
        public int Size(float value)=>Mathf.RoundToInt(value);
        public Sprite Icon(PanelIcon icon)=>RerunPanelIcons.Get(icon);
    }
}
