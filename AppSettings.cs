namespace WindowToggler

{

    public class AppSettings

    {

        public bool HandleSpecialCases { get; set; } = true;

        public bool SelectiveToggle { get; set; } = true;

        public bool Logging { get; set; } = true;

        public bool TopmostActivationFix { get; set; } = true;

        public bool GroupAActiveSuppressionFix { get; set; } = true;

        public bool ForegroundChurnSuppressionFix { get; set; } = true;

        public bool GmAutoMinWork { get; set; } = false;

        public bool GmAutoMinOther { get; set; } = false;

    }

}