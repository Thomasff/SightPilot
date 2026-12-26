# Models, API and keys

All of this is under “Settings → Model API”. It runs on the user's own key, and the provider charges for it.

## Two kinds of models

- **Main model:** Used for reading the screen, using the computer and working with files. DeepSeek is recommended and has been tested.
- **Quick model (optional):** Cheap and fast, only for small jobs that need no images: naming chats, telling whether what was heard was meant for the assistant, and reviewing commands. Qwen (Alibaba Cloud) is recommended and has been tested. It works without one too, the main model then does these small jobs.

## Changing the API, or adding another

1. Click “Add main model”. For the cheap one, click “Add quick model”.
2. For “Provider”, choose the recommended one, and only the key has to be pasted. A button next to it opens the web page where you get a key. For any other provider, choose “Other” and fill in the model name, base URL and API key. The first two come from the provider's documentation. Don't guess them for the user.
3. Click “Save”, and it is used right away. Then click “Test connection”, which says whether it connects, whether it can see images and how accurately it clicks.

- To switch to one already added, click its name. This applies from the next task. To change or delete one, click “···” to its right. Several keys from the same provider can also be added, one entry each.
- GPT, Claude, SiliconFlow and others work if their API is compatible with the OpenAI format. Enter them under “Other”. The main model must also be able to see images, and ones that haven't been tested may miss when clicking.
- GPT-6 Astra and GPT-6.1 Sol can't use tools through this kind of API. As the main model, they can't work with files in the background, and the memory assistant doesn't work.
- Models on the user's own computer (such as Ollama) work the same way. The address can start with http://localhost, and if no key is needed, type any few characters. For one on another computer in the local network, use its IP address, such as http://192.168.1.20:11434/v1. This isn't encrypted, so only do it in a network you trust. All other addresses must start with https. The first time, the model has to load, which may take a minute or two. The service's own context length has to be set to at least 64000 too.
- The base URL ends at the /v1 part, without /responses or the like after it, and without a ? and what follows it. For Azure it is https://RESOURCE.openai.azure.com/openai/v1, and the model name is the name of the deployment.
- “Context length (optional)” is the most tokens the model can take at once, at least 64000. If not sure, leave it empty.

## Common questions

- **Out of credit, or wrong key:** Top up on the provider's website, or switch to another key on this page, then come back and click “Try again”. The task is still there.
- **Where the key is kept:** Only on this computer, encrypted by Windows for the user's account. It is not shown again once saved.
- **Saving money:** Set up a quick model; turn off “Always listening” when it is not needed; click “New chat” when changing the subject. See how much was used under “Settings → Usage”. It shows only tokens, not money.
