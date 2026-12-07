using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using VapePetApp.Alive;

partial class VapePet
{
    static string AnimationCategoryTitle(AnimationCategory category) => category switch
    {
        AnimationCategory.Daily => "Повседневная жизнь",
        AnimationCategory.Movement => "Передвижение",
        AnimationCategory.Play => "Самостоятельные игры",
        AnimationCategory.Emotion => "Эмоциональные реакции",
        AnimationCategory.Music => "Музыкальные анимации",
        _ => "Особенные занятия"
    };

    void AddAnimationStudio(ToolStripMenuItem settings)
    {
        var studio = new ToolStripMenuItem("Анимации", Badge("▶", MenuAc));
        var activity = new ToolStripMenuItem("Частота активности");
        string[] labels = { "Минимальная", "Спокойная", "Обычная", "Активная", "Максимальная" };
        for (int i = 0; i < labels.Length; i++)
        {
            int value = i;
            var choice = new ToolStripMenuItem(labels[i]) { Checked = petOptions.AnimationActivity == i };
            choice.Click += delegate
            {
                petOptions.AnimationActivity = value;
                foreach (ToolStripMenuItem sibling in activity.DropDownItems) sibling.Checked = ReferenceEquals(sibling, choice);
                SavePetOptions();
            };
            activity.DropDownItems.Add(choice);
        }
        studio.DropDownItems.Add(activity);
        studio.DropDownItems.Add("Остановить ручной предпросмотр", null, delegate { StopAliveAnimation(); });

        foreach (var group in AnimationCatalog.Items.GroupBy(item => item.Category))
        {
            var category = new ToolStripMenuItem(AnimationCategoryTitle(group.Key));
            foreach (AnimationDefinition definition in group)
            {
                var animation = new ToolStripMenuItem(definition.Title);
                bool enabled = petOptions.DisabledAnimations?.Contains(definition.Id) != true;
                var toggle = new ToolStripMenuItem("Разрешить автономный запуск") { Checked = enabled, CheckOnClick = true };
                MakeToggle(toggle);
                toggle.Click += delegate
                {
                    var disabled = new HashSet<string>(petOptions.DisabledAnimations ?? Array.Empty<string>(), StringComparer.Ordinal);
                    if (toggle.Checked) disabled.Remove(definition.Id); else disabled.Add(definition.Id);
                    petOptions.DisabledAnimations = disabled.OrderBy(id => id, StringComparer.Ordinal).ToArray();
                    SavePetOptions();
                };
                if (definition.Category != AnimationCategory.Music)
                    animation.DropDownItems.Add(toggle);
                animation.DropDownItems.Add("Предпросмотр", Badge("▶", MenuAc), delegate
                {
                    BeginInvoke((Action)delegate
                    {
                        if (!PreviewAliveAnimation(definition.Id, out string reason))
                            MessageBox.Show(this, reason, "Студия анимаций", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    });
                });
                category.DropDownItems.Add(animation);
            }
            studio.DropDownItems.Add(category);
        }
        settings.DropDownItems.Add(studio);
    }

    void AddAliveInteractions(ToolStripMenuItem settings)
    {
        var interactions = new ToolStripMenuItem("Взаимодействия", Badge("♥", MenuAc));
        (string Title, string Id, bool Rating)[] actions =
        {
            ("Погладить", "purr", false), ("Похвалить", "joy", true),
            ("Поиграть", "yarn", false), ("Предложить отдохнуть", "curl_up", false),
            ("Привлечь внимание", "curious", false)
        };
        foreach (var action in actions)
            interactions.DropDownItems.Add(action.Title, null, delegate
            {
                BeginInvoke((Action)delegate
                {
                    if (InteractAlive(action.Id) && action.Rating) RateAlive(AliveSignal.Positive);
                });
            });
        settings.DropDownItems.Add(interactions);
    }
}
