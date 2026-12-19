using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    [CustomPropertyDrawer(typeof(StateValue))]
    internal sealed class StateValueDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var container = new VisualElement();
            var type = property.FindPropertyRelative("type");
            var field = new PropertyField(type, property.displayName + " Type");
            var value = new PropertyField();
            container.Add(field);
            container.Add(value);
            void UpdateField() => value.BindProperty(property.FindPropertyRelative((StateValueType)type.intValue switch
            {
                StateValueType.Int32 => "intValue",
                StateValueType.String => "stringValue",
                _ => "boolValue"
            }));
            field.RegisterValueChangeCallback(_ => UpdateField());
            UpdateField();
            return container;
        }
    }
}
