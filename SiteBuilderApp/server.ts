import express from 'express';
import cors from 'cors';
import { GoogleGenAI, Type } from '@google/genai';
import fs from 'fs';
import path from 'path';

const app = express();
app.use(cors());
app.use(express.json());

const PORT = 3001;

function getApiKey(): string | undefined {
  // 1. Try Environment Variable
  if (process.env.GEMINI_API_KEY) return process.env.GEMINI_API_KEY;

  // 2. Try settings.json from C# app
  const searchPaths = [
    path.join(process.cwd(), 'settings.json'),
    path.join(process.cwd(), 'bin', 'Debug', 'net8.0-windows', 'settings.json'),
    path.join(process.cwd(), 'bin', 'Release', 'net8.0-windows', 'settings.json'),
    path.join(__dirname, 'settings.json')
  ];

  for (const p of searchPaths) {
    if (fs.existsSync(p)) {
      try {
        const settings = JSON.parse(fs.readFileSync(p, 'utf8'));
        if (settings.GeminiApiKey) return settings.GeminiApiKey;
      } catch (err) {
        console.error(`Error parsing ${p}:`, err);
      }
    }
  }

  return undefined;
}

app.get('/health', (req, res) => {
  res.send('OK');
});

app.post('/api/generate-checks', async (req, res) => {
  const { title, description, complexity, type = 'js', referenceFiles = {}, teacherComment = "" } = req.body;
  const apiKey = getApiKey();

  if (!apiKey) {
    return res.status(400).json({ error: 'Gemini API Key is not configured. Please set it in App Settings.' });
  }

  try {
    const ai = new GoogleGenAI({ 
      apiKey,
      httpOptions: {
        headers: {
          'User-Agent': 'aistudio-build',
        }
      }
    });

    let context = "";
    if (referenceFiles && Object.keys(referenceFiles).length > 0) {
      context = "\nREFERENCE SOURCE CODE FILES:\n";
      for (const [filename, content] of Object.entries(referenceFiles)) {
        context += `--- File: ${filename} ---\n${content}\n\n`;
      }
    }

    let commentPrompt = "";
    if (teacherComment) {
      commentPrompt = `\nADDITIONAL TEACHER INSTRUCTIONS/COMMENT:\n${teacherComment}\n`;
    }

    const prompt = `
      You are an expert web development instructor.
      Generate automated verification tests (${type === 'js' ? 'JavaScript' : 'PHP'}) for a student task.
      ${context}
      ${commentPrompt}
      
      TASK DETAILS:
      Title: ${title}
      Description: ${description}
      Complexity: ${complexity}
      Targeting: ${String(type).toUpperCase()} validation
      
      CODE STYLE & FORMATTING:
      - Return BEAUTIFULLY FORMATTED, READABLE code with proper indentation (2 spaces) and manual NEWLINES.
      - Each statement MUST be on its own line.
      - DO NOT return minified code or code on a single long line.
      
      JS TEST REQUIREMENTS (if applicable):
      - This code will be executed in a browser environment (DOM accessible).
      - It must be valid JavaScript.
      - Logic: Perform checks on elements, contents, or behaviors.
      - ROBUSTNESS: Students might use different IDs or class names than the reference code. Do NOT rely ONLY on hardcoded IDs from the reference. 
      - Use robust selectors: If an element with a specific ID is not found, try finding it by tag name and text content, or other semantic properties.
      - Result: It should return an array of strings (error messages) if any check fails, or null/empty array if it passes.
      - Example: 
        const errors = [];
        if (!document.querySelector('h1')) {
          errors.push('Missing H1 tag');
        }
        return errors;

      PHP TEST REQUIREMENTS (if applicable):
      - This code will be wrapped in a PHP script that provides an '$errors' array.
      - Logic: Perform database checks or server-side logic validation.
      - Result: Populate the '$errors' array with strings.
      - IMPORTANT: Use proper indentation and newlines in the generated PHP code.
      - Example:
        if (!file_exists('config.php')) { 
          $errors[] = "Config folder missing"; 
        }

      GOAL:
      Use the provided REFERENCE SOURCE CODE (if any) to understand exactly what the student should have implemented.
      The tests should verify if the student correctly implemented the features seen in the reference code.

      RESPONSE FORMAT:
      Return a JSON object with "js" and "php" properties.
      If you are only asked for one type, set the other to an empty string.
    `;

    // Retry logic for 503 errors and spikes
    const maxRetries = 3;
    let lastError: any;
    
    for (let i = 0; i < maxRetries; i++) {
        try {
            const response = await ai.models.generateContent({
                model: "gemini-3.5-flash",
                contents: prompt,
                config: {
                    responseMimeType: "application/json",
                    responseSchema: {
                        type: Type.OBJECT,
                        properties: {
                            js: { type: Type.STRING },
                            php: { type: Type.STRING }
                        },
                        required: ["js", "php"]
                    }
                }
            });

            const text = response.text;
            if (!text) throw new Error("Empty response from AI");
            
            const data = JSON.parse(text);
            return res.json(data);
        } catch (error: any) {
            lastError = error;
            console.error(`Attempt ${i+1} failed:`, error.message);
            
            // If it's a 503 or overload, wait and retry
            const isRetryable = error.message?.includes('503') || error.message?.includes('UNAVAILABLE') || error.message?.includes('demand');
            if (isRetryable && i < maxRetries - 1) {
                const waitTime = Math.pow(2, i) * 1000 + Math.random() * 1000;
                await new Promise(resolve => setTimeout(resolve, waitTime));
                continue;
            }
            break;
        }
    }

    throw lastError;
  } catch (error: any) {
    console.error('Gemini error:', error);
    res.status(500).json({ error: error.message });
  }
});

app.listen(PORT, '127.0.0.1', () => {
  console.log(`AI Assist server running on http://127.0.0.1:${PORT}`);
});

