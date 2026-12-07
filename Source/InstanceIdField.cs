using ColossalFramework.UI;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static class InstanceIdField
    {
        internal static UITextField Add(UIPanel panel, Vector3 position, Vector2 size)
        {
            UIComponent template = UITemplateManager.Peek("OptionsTextfieldTemplate");
            UITextField original = template == null ? null : template.Find<UITextField>("Text Field");
            UITextField field;
            if (original != null)
            {
                GameObject copy = UnityEngine.Object.Instantiate(original.gameObject);
                field = (UITextField)panel.AttachUIComponent(copy);
            }
            else
            {
                field = panel.AddUIComponent<UITextField>();
                field.normalBgSprite = "TextFieldPanel";
                field.focusedBgSprite = "TextFieldPanelHovered";
                field.selectionSprite = "EmptySprite";
            }

            field.anchor = UIAnchorStyle.Top | UIAnchorStyle.Left;
            field.size = size;
            field.relativePosition = position;
            field.padding = new RectOffset(6, 6, 4, 4);
            field.isInteractive = true;
            field.canFocus = true;
            field.builtinKeyNavigation = true;
            field.readOnly = false;
            field.numericalOnly = true;
            field.allowFloats = false;
            field.allowNegative = false;
            field.submitOnFocusLost = true;
            field.maxLength = 10;
            field.text = "";
            return field;
        }
    }
}
