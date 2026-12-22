static std::vector<Chat> seed() {
  return {
      {"Mira Chen",
       0,
       {{"I found a quiet cove just past the lighthouse.", false},
        {"That sounds perfect for Saturday.", true},
        {"Meet at the ferry at nine?", false}}},
      {"Jon Bell",
       2,
       {{"Back in the darkroom today.", false},
        {"How did the film turn out?", true},
        {"The blue hour shots are ready.", false}}},
      {"Lea Santos",
       1,
       {{"What should I bring?", false},
        {"Something for the boat ride?", true},
        {"I’ll pack some peaches.", false}}},
      {"Eli Park",
       0,
       {{"Do you still need a tripod?", false},
        {"Yes, if it fits in your bag.", true},
        {"Already packed!", false}}},
      {"Nora West",
       0,
       {{"The tide charts are in.", false},
        {"Any luck for the weekend?", true},
        {"Low tide is at noon.", false}}},
  };
}
static constexpr const char *replies[] = {
    "The ferry is running on time.",           "I’ll bring my camera.",
    "Just checked the forecast. Clear skies!", "See you on the pier.",
    "Save me a seat by the window.",           "Coffee before we head out?",
};
