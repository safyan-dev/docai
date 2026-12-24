namespace DocAI.Rag;

public interface IIntentClassifier
{
    ChatIntent Classify(string message);
}