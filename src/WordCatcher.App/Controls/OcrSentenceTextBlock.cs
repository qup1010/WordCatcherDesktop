using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using WordCatcher.App.ViewModels;

namespace WordCatcher.App.Controls;

public sealed class OcrSentenceTextBlock : TextBlock
{
    public static readonly DependencyProperty PreviewProperty = DependencyProperty.Register(
        nameof(Preview), typeof(OcrSentencePreview), typeof(OcrSentenceTextBlock),
        new PropertyMetadata(null, (element, _) => ((OcrSentenceTextBlock)element).RenderPreview()));

    public OcrSentencePreview? Preview
    {
        get => (OcrSentencePreview?)GetValue(PreviewProperty);
        set => SetValue(PreviewProperty, value);
    }

    public static readonly DependencyProperty WordCommandProperty = DependencyProperty.Register(
        nameof(WordCommand), typeof(ICommand), typeof(OcrSentenceTextBlock),
        new PropertyMetadata(null, (element, change) =>
        {
            foreach (var link in ((OcrSentenceTextBlock)element).Inlines.OfType<Hyperlink>())
                link.Command = (ICommand?)change.NewValue;
        }));

    public ICommand? WordCommand
    {
        get => (ICommand?)GetValue(WordCommandProperty);
        set => SetValue(WordCommandProperty, value);
    }

    private void RenderPreview()
    {
        Inlines.Clear();
        if (Preview is not { } preview)
            return;

        var sentence = preview.Capture.Sentence;
        var end = 0;
        foreach (var token in preview.Tokens)
        {
            if (token.Offset < end || token.Length <= 0 || token.Offset > sentence.Length - token.Length)
                continue;
            if (token.Offset > end)
                Inlines.Add(new Run(sentence[end..token.Offset]));
            var link = new Hyperlink(new Run(token.Text))
            {
                Command = WordCommand,
                CommandParameter = token
            };
            link.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
            Inlines.Add(link);
            end = token.Offset + token.Length;
        }
        if (end < sentence.Length)
            Inlines.Add(new Run(sentence[end..]));
    }
}
